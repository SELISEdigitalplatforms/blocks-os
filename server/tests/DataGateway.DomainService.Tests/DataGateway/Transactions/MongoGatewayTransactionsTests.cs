using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Tests.Infrastructure;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using static DataGateway.DomainService.Tests.Transactions.TransactionTestBed;

namespace DataGateway.DomainService.Tests.Transactions;

/// <summary>
/// <see cref="MongoGatewayTransactions"/> on a one-node replica set (spec §6.5, §12): commit and rollback across
/// collections, after-write work held until the commit, the retry classes with a fault-injecting session, pinning.
/// </summary>
[Collection("MongoReplicaSet")]
public class MongoGatewayTransactionsTests
{
    private readonly MongoReplicaSetFixture _fixture;
    private readonly TransactionTestBed _bed;

    public MongoGatewayTransactionsTests(MongoReplicaSetFixture fixture)
    {
        _fixture = fixture;
        _bed = new TransactionTestBed(fixture.CreateDatabase());
    }

    [Fact]
    public async Task Commit_SavesEveryWrite_AndEnqueuesTheHeldAfterWriteWorkInOrderAfterTheCommit()
    {
        var engine = _bed.Engine();
        var queuedInside = -1;

        var ids = await _bed.Transactions.RunAtomicAsync(async _ =>
        {
            var first = await engine.InsertAsync(Person(), Insert("a"));
            var many = await engine.InsertManyAsync(Person(), new InsertManyCommand("insertPersons",
                new Lazy<List<Dictionary<string, object?>>>(() => [new() { ["Name"] = "b0" }, new() { ["Name"] = "b1" }])));
            await engine.UpdateManyAsync(Person(), new UpdateManyCommand("updatePersons", Where("Name", "a"),
                new Lazy<Dictionary<string, object?>>(() => new() { ["Tag"] = "t" })));
            queuedInside = _bed.Queue.Items.Count;
            return (first.ItemId, many.ItemIds);
        }, CancellationToken.None);

        queuedInside.Should().Be(0, "nothing is enqueued before the commit");
        _bed.Count().Should().Be(3);
        (await _bed.Coll().Find(new BsonDocument("_id", ids.ItemId)).FirstAsync())["Tag"].AsString.Should().Be("t");
        _bed.Queue.Items.Should().HaveCount(3);
        await _bed.Queue.RunAllAsync();
        _bed.Published.Should().Equal("Inserted:1", "Inserted:2", "Updated:1");
        _bed.Sessions.CommitCalls.Should().Be(1);
    }

    [Fact]
    public async Task Failure_RollsBackEveryCollection_IncludingArchiveRows_AndRethrowsUnchanged()
    {
        await _bed.SeedAsync(3, "old");
        var engine = _bed.Engine();
        var calls = 0;

        var act = () => _bed.Transactions.RunAtomicAsync<int>(async _ =>
        {
            calls++;
            await engine.InsertAsync(Person(), Insert("new", id: "new-1"));
            await engine.DeleteManyAsync(Person(), new DeleteManyCommand("deletePersons", Where("Tag", "old"), HardDelete: false));
            // A duplicate ItemId: the engine's own 409 refusal.
            await engine.InsertAsync(Person(), Insert("dup", id: "new-1"));
            return 0;
        }, CancellationToken.None);

        var thrown = await act.Should().ThrowAsync<GatewayException>();
        thrown.Which.FieldErrors.Should().ContainSingle(e => e.ValidationType == "Unique");
        calls.Should().Be(1, "a refusal is not retried");
        _bed.Count().Should().Be(3);
        _bed.Coll().CountDocuments(new BsonDocument("Name", "new")).Should().Be(0);
        _bed.Count("ObjectAuditLogs").Should().Be(0);
        _bed.Queue.Items.Should().BeEmpty();
        _bed.Sessions.AbortCalls.Should().Be(1);
        _bed.Sessions.CommitCalls.Should().Be(0);
    }

    [Fact]
    public async Task OtherException_AbortsAndIsRethrownUnchanged_WithoutRetry()
    {
        var original = new InvalidOperationException("boom");
        var calls = 0;

        var act = () => _bed.Transactions.RunAtomicAsync<int>(async _ =>
        {
            calls++;
            await _bed.Engine().InsertAsync(Person(), Insert("x"));
            throw original;
        }, CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(original);
        calls.Should().Be(1);
        _bed.Count().Should().Be(0);
        _bed.Queue.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task TransientError_OnEveryAttempt_RetriesThreeTimes_ThenConflict()
    {
        var calls = 0;

        var act = () => _bed.Transactions.RunAtomicAsync<int>(async _ =>
        {
            calls++;
            await _bed.Engine().InsertAsync(Person(), Insert("try" + calls));
            throw CommandError(112, "WriteConflict", MongoGatewayTransactions.TransientTransactionErrorLabel);
        }, CancellationToken.None);

        (await act.Should().ThrowAsync<GatewayTransactionException>()).Which.Kind.Should().Be(GatewayTransactionFailure.Conflict);
        calls.Should().Be(4);
        _bed.BackOffs.Should().Equal(1, 2, 3);
        _bed.Count().Should().Be(0);
        _bed.Queue.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task ConflictThrownByWork_IsRetried_AndOnlyTheCommittedAttemptsWorkIsEnqueued()
    {
        var calls = 0;

        var result = await _bed.Transactions.RunAtomicAsync(async _ =>
        {
            calls++;
            var inserted = await _bed.Engine().InsertAsync(Person(), Insert("attempt" + calls));
            if (calls == 1)
                throw new GatewayTransactionException(GatewayTransactionFailure.Conflict, "race");
            return inserted.ItemId;
        }, CancellationToken.None);

        calls.Should().Be(2);
        _bed.Count().Should().Be(1);
        (await _bed.Coll().Find(new BsonDocument("_id", result)).FirstAsync())["Name"].AsString.Should().Be("attempt2");
        _bed.Queue.Items.Should().ContainSingle();
    }

    [Fact]
    public async Task UnknownCommitResult_OnAllFourCommits_CommitUnknown_WorkRunOnce_NothingEnqueued()
    {
        _bed.Sessions.CommitFault = _ => CommandError(50, "MaxTimeMSExpired", MongoGatewayTransactions.UnknownTransactionCommitResultLabel);
        var calls = 0;

        var act = () => _bed.Transactions.RunAtomicAsync(async _ =>
        {
            calls++;
            await _bed.Engine().InsertAsync(Person(), Insert("a"));
            await _bed.Engine().InsertAsync(Person(), Insert("b"));
            return 0;
        }, CancellationToken.None);

        var thrown = await act.Should().ThrowAsync<GatewayTransactionException>();
        thrown.Which.Kind.Should().Be(GatewayTransactionFailure.CommitUnknown);
        thrown.Which.InnerException.Should().BeOfType<MongoCommandException>();
        _bed.Sessions.CommitCalls.Should().Be(4);
        calls.Should().Be(1);
        _bed.Queue.Items.Should().BeEmpty();
        _bed.Sessions.AbortCalls.Should().Be(0, "a commit was sent: never aborted after it");
    }

    [Fact]
    public async Task UnknownCommitResult_Twice_ThenCommitted_EnqueuesAfterTheCommit()
    {
        _bed.Sessions.CommitFault = call => call <= 2
            ? CommandError(50, "MaxTimeMSExpired", MongoGatewayTransactions.UnknownTransactionCommitResultLabel)
            : null;

        await _bed.Transactions.RunAtomicAsync(async _ =>
        {
            await _bed.Engine().InsertAsync(Person(), Insert("a"));
            return 0;
        }, CancellationToken.None);

        _bed.Sessions.CommitCalls.Should().Be(3);
        _bed.Count().Should().Be(1);
        _bed.Queue.Items.Should().ContainSingle();
    }

    [Fact]
    public async Task UnknownCommitResult_ThenNoSuchTransaction_IsATimeout()
    {
        _bed.Sessions.CommitFault = call => call == 1
            ? CommandError(50, "MaxTimeMSExpired", MongoGatewayTransactions.UnknownTransactionCommitResultLabel)
            : CommandError(251, "NoSuchTransaction", MongoGatewayTransactions.TransientTransactionErrorLabel);
        var calls = 0;

        var act = () => _bed.Transactions.RunAtomicAsync(async _ =>
        {
            calls++;
            await _bed.Engine().InsertAsync(Person(), Insert("a"));
            return 0;
        }, CancellationToken.None);

        (await act.Should().ThrowAsync<GatewayTransactionException>()).Which.Kind.Should().Be(GatewayTransactionFailure.Timeout);
        _bed.Sessions.CommitCalls.Should().Be(2);
        calls.Should().Be(1, "a timeout is not retried");
        _bed.Queue.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task TooLargeAtCommit_IsTooLarge_NotRetried()
    {
        _bed.Sessions.CommitFault = _ => CommandError(257, "TransactionTooLarge");
        var calls = 0;

        var act = () => _bed.Transactions.RunAtomicAsync(_ => Task.FromResult(++calls), CancellationToken.None);

        (await act.Should().ThrowAsync<GatewayTransactionException>()).Which.Kind.Should().Be(GatewayTransactionFailure.TooLarge);
        calls.Should().Be(1);
    }

    [Fact]
    public async Task IllegalOperation_OnATransactionCommand_IsNotSupported_AndCachedAsNotAvailable()
    {
        var hellos = 0;
        var bed = new TransactionTestBed(_fixture.CreateDatabase(), TopologyProbeTests.Counting(() => hellos++));

        (await bed.Transactions.CheckAtomicSupportAsync(CancellationToken.None)).Should().Be(AtomicBatchSupport.Available);
        var act = () => bed.Transactions.RunAtomicAsync<int>(
            _ => throw CommandError(20, "IllegalOperation"), CancellationToken.None);

        (await act.Should().ThrowAsync<GatewayTransactionException>()).Which.Kind.Should().Be(GatewayTransactionFailure.NotSupported);
        (await bed.Transactions.CheckAtomicSupportAsync(CancellationToken.None)).Should().Be(AtomicBatchSupport.NotAvailable);
        hellos.Should().Be(1);
    }

    [Fact]
    public async Task IllegalOperation_AfterACommandSucceeded_IsAnOperationError_RolledBack_CacheUntouched()
    {
        var hellos = 0;
        var bed = new TransactionTestBed(_fixture.CreateDatabase(), TopologyProbeTests.Counting(() => hellos++));
        (await bed.Transactions.CheckAtomicSupportAsync(CancellationToken.None)).Should().Be(AtomicBatchSupport.Available);
        var refusal = CommandError(20, "IllegalOperation");
        var calls = 0;

        var act = () => bed.Transactions.RunAtomicAsync<int>(async _ =>
        {
            calls++;
            await bed.Engine().InsertAsync(Person(), Insert("first"));
            throw refusal;
        }, CancellationToken.None);

        (await act.Should().ThrowAsync<MongoCommandException>()).Which.Should().BeSameAs(refusal);
        calls.Should().Be(1);
        bed.Count().Should().Be(0);
        (await bed.Transactions.CheckAtomicSupportAsync(CancellationToken.None)).Should().Be(AtomicBatchSupport.Available);
        hellos.Should().Be(1);
    }

    [Fact]
    public async Task UnknownCommit_ThenATimeoutOnTheCommitRetry_IsCommitUnknown_NotRethrown()
    {
        _bed.Sessions.CommitFault = call => call == 1
            ? CommandError(50, "MaxTimeMSExpired", MongoGatewayTransactions.UnknownTransactionCommitResultLabel)
            : new TimeoutException("server selection timed out");
        var calls = 0;

        var act = () => _bed.Transactions.RunAtomicAsync(async _ =>
        {
            calls++;
            await _bed.Engine().InsertAsync(Person(), Insert("a"));
            return 0;
        }, CancellationToken.None);

        var thrown = await act.Should().ThrowAsync<GatewayTransactionException>();
        thrown.Which.Kind.Should().Be(GatewayTransactionFailure.CommitUnknown);
        thrown.Which.InnerException.Should().BeOfType<TimeoutException>();
        _bed.Sessions.CommitCalls.Should().Be(2);
        calls.Should().Be(1);
        _bed.Queue.Items.Should().BeEmpty();
        _bed.Sessions.AbortCalls.Should().Be(0);
    }

    [Fact]
    public async Task UnclassifiedServerErrorOnTheCommit_IsCommitUnknown()
    {
        _bed.Sessions.CommitFault = _ => CommandError(11600, "InterruptedAtShutdown");

        var act = () => _bed.Transactions.RunAtomicAsync(async _ =>
        {
            await _bed.Engine().InsertAsync(Person(), Insert("a"));
            return 0;
        }, CancellationToken.None);

        (await act.Should().ThrowAsync<GatewayTransactionException>()).Which.Kind.Should().Be(GatewayTransactionFailure.CommitUnknown);
        _bed.Sessions.CommitCalls.Should().Be(1);
        _bed.Queue.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task ReadsInTheTransaction_SeeItsOwnWrites_AndDistinctRunsAsAnAggregation()
    {
        await _bed.Coll("Tags").InsertOneAsync(new BsonDocument { { "_id", "t0" }, { "Values", new BsonArray { "x", "y" } } });
        List<BsonValue>? inside = null;
        BsonDocument? read = null;

        await _bed.Transactions.RunAtomicAsync(async _ =>
        {
            await _bed.Repository.InsertAsync("Tags", new BsonDocument { { "_id", "t1" }, { "Values", new BsonArray { "z" } } });
            read = await _bed.Repository.GetItemAsync("Tags", "t1");
            inside = await _bed.Repository.GetDistinctValuesAsync("Tags", "Values", [new BsonString("x"), new BsonString("z"), new BsonString("q")]);
            return 0;
        }, CancellationToken.None);

        read.Should().NotBeNull();
        inside!.Select(v => v.AsString).Should().BeEquivalentTo(["x", "y", "z"], "as distinct: the elements of the matching lists");
        var outside = await _bed.Repository.GetDistinctValuesAsync("Tags", "Values", [new BsonString("x"), new BsonString("z"), new BsonString("q")]);
        outside.Select(v => v.AsString).Should().BeEquivalentTo(inside.Select(v => v.AsString));
    }

    [Fact]
    public async Task WritesOutsideTheSession_DoNotSeeTheUncommittedTransaction()
    {
        long seenOutside = -1;

        await _bed.Transactions.RunAtomicAsync(async _ =>
        {
            await _bed.Engine().InsertAsync(Person(), Insert("pending"));
            seenOutside = await _bed.Coll().CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty);
            return 0;
        }, CancellationToken.None);

        seenOutside.Should().Be(0);
        _bed.Count().Should().Be(1);
    }

    [Fact]
    public async Task ConcurrentBatches_OnTheSameDocument_BothEventuallyCommit_OrOneConflicts()
    {
        await _bed.SeedAsync(1, "c");
        var gate = new TaskCompletionSource();
        var firstWrote = new TaskCompletionSource();
        var secondCalls = 0;

        var first = Task.Run(() => _bed.Transactions.RunAtomicAsync(async _ =>
        {
            await _bed.Repository.UpdateAsync(Collection, new BsonDocument("_id", "c-0"), new BsonDocument("Name", "first"));
            firstWrote.TrySetResult();
            await gate.Task;
            return 1;
        }, CancellationToken.None));

        await firstWrote.Task;
        var second = Task.Run(() => _bed.Transactions.RunAtomicAsync(async _ =>
        {
            if (Interlocked.Increment(ref secondCalls) == 1)
            {
                try
                {
                    await _bed.Repository.UpdateAsync(Collection, new BsonDocument("_id", "c-0"), new BsonDocument("Name", "second"));
                }
                finally
                {
                    gate.TrySetResult();
                }
            }
            else
            {
                await _bed.Repository.UpdateAsync(Collection, new BsonDocument("_id", "c-0"), new BsonDocument("Name", "second"));
            }
            return 2;
        }, CancellationToken.None));

        await Task.WhenAll(first, second);
        secondCalls.Should().BeGreaterThan(1, "the write conflict is retried as a whole");
        (await _bed.Coll().Find(new BsonDocument("_id", "c-0")).FirstAsync())["Name"].AsString.Should().Be("second");
    }

    [Fact]
    public async Task Pinning_ConfigChangeDuringTheBatch_KeepsEveryCallOnTheSourceResolvedAtItsStart()
    {
        var custom = _fixture.CreateDatabase();

        await _bed.Transactions.RunPinnedAsync(async () =>
        {
            await _bed.Engine().InsertAsync(Person(), Insert("before"));
            _bed.SwitchToCustom(custom);
            await _bed.Engine().InsertAsync(Person(), Insert("after"));
            return 0;
        });

        _bed.Count().Should().Be(2);
        custom.GetCollection<BsonDocument>(Collection).CountDocuments(FilterDefinition<BsonDocument>.Empty).Should().Be(0);

        // A later call, outside the batch, follows the new configuration.
        await _bed.Engine().InsertAsync(Person(), Insert("later"));
        custom.GetCollection<BsonDocument>(Collection).CountDocuments(FilterDefinition<BsonDocument>.Empty).Should().Be(1);
        GatewayWriteScope.Current.Should().BeNull();
    }

    [Fact]
    public async Task Pinning_AtomicBatch_UsesTheCustomSourceResolvedAtItsStart()
    {
        var custom = _fixture.CreateDatabase();
        _bed.SwitchToCustom(custom);

        await _bed.Transactions.RunAtomicAsync(async _ =>
        {
            await _bed.Engine().InsertAsync(Person(), Insert("a"));
            await _bed.Engine().InsertAsync(Person(), Insert("b"));
            return 0;
        }, CancellationToken.None);

        custom.GetCollection<BsonDocument>(Collection).CountDocuments(FilterDefinition<BsonDocument>.Empty).Should().Be(2);
        _bed.Count().Should().Be(0);
        _bed.ClientCache.Verify(c => c.GetAsync(Tenant, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once());
    }

    [Fact]
    public async Task NestedAtomic_IsRefused()
    {
        var act = () => _bed.Transactions.RunAtomicAsync(
            ct => _bed.Transactions.RunAtomicAsync(_ => Task.FromResult(1), ct), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task InsertMany_InATransaction_IsAllOrNothing()
    {
        await _bed.SeedAsync(1, "dup");
        var act = () => _bed.Transactions.RunAtomicAsync(async _ =>
        {
            await _bed.Engine().InsertManyAsync(Person(), new InsertManyCommand("insertPersons",
                new Lazy<List<Dictionary<string, object?>>>(() =>
                [
                    new() { ["Name"] = "fresh" },
                    new() { ["_id"] = "dup-0", ["Name"] = "clash" },
                ])));
            return 0;
        }, CancellationToken.None);

        await act.Should().ThrowAsync<GatewayException>();
        _bed.Count().Should().Be(1);
        _bed.Coll().CountDocuments(new BsonDocument("Name", "fresh")).Should().Be(0);
    }
}
