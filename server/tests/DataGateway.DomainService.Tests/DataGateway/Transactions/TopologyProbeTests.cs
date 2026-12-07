using DataGateway.DomainService.DataSources;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Tests.Infrastructure;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using static DataGateway.DomainService.Tests.Transactions.TransactionTestBed;

namespace DataGateway.DomainService.Tests.Transactions;

/// <summary>
/// The topology probe (spec §6.5 Topology, H8, C20) and the failure classes (C6), without a server.
/// </summary>
public class TopologyProbeTests
{
    /// <summary>A probe sending the real <c>hello</c>, counting each.</summary>
    internal static DataSourceTopologyProbe Counting(Action onHello) =>
        new((client, ct) =>
        {
            onHello();
            return client.GetDatabase("admin").RunCommandAsync<BsonDocument>(new BsonDocument("hello", 1), cancellationToken: ct);
        });

    [Theory]
    [InlineData("{ isWritablePrimary: true, setName: 'rs0' }", AtomicBatchSupport.Available)]
    [InlineData("{ isWritablePrimary: true, msg: 'isdbgrid' }", AtomicBatchSupport.Available)]
    [InlineData("{ isWritablePrimary: true }", AtomicBatchSupport.NotAvailable)]
    [InlineData("{ isWritablePrimary: true, msg: 'other' }", AtomicBatchSupport.NotAvailable)]
    public void Classify_SetNameOrMongos_IsAvailable(string hello, AtomicBatchSupport expected) =>
        DataSourceTopologyProbe.Classify(BsonDocument.Parse(hello)).Should().Be(expected);

    [Fact]
    public async Task OneHelloPerClient_ANewClientIsAskedAgain()
    {
        var hellos = 0;
        var probe = new DataSourceTopologyProbe((_, _) =>
        {
            hellos++;
            return Task.FromResult(BsonDocument.Parse("{ setName: 'rs0' }"));
        });
        var first = new MongoClient("mongodb://localhost:1");
        var second = new MongoClient("mongodb://localhost:2");

        (await probe.GetAsync(first, CancellationToken.None)).Should().Be(AtomicBatchSupport.Available);
        (await probe.GetAsync(first, CancellationToken.None)).Should().Be(AtomicBatchSupport.Available);
        hellos.Should().Be(1);

        (await probe.GetAsync(second, CancellationToken.None)).Should().Be(AtomicBatchSupport.Available);
        hellos.Should().Be(2);
    }

    [Fact]
    public async Task FailedHello_Throws_AndCachesNothing()
    {
        var hellos = 0;
        var probe = new DataSourceTopologyProbe((_, _) =>
        {
            hellos++;
            return hellos == 1
                ? Task.FromException<BsonDocument>(new TimeoutException("no server"))
                : Task.FromResult(BsonDocument.Parse("{ isWritablePrimary: true }"));
        });
        var client = new MongoClient("mongodb://localhost:1");

        var act = () => probe.GetAsync(client, CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>();
        (await probe.GetAsync(client, CancellationToken.None)).Should().Be(AtomicBatchSupport.NotAvailable);
        hellos.Should().Be(2, "the failure was not cached");
    }

    [Fact]
    public async Task ACallerThatStopsWaiting_DoesNotCancelTheSharedHello()
    {
        var hellos = 0;
        var tokens = new List<CancellationToken>();
        var reply = new TaskCompletionSource<BsonDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = new DataSourceTopologyProbe((_, ct) =>
        {
            hellos++;
            tokens.Add(ct);
            return reply.Task;
        });
        var client = new MongoClient("mongodb://localhost:1");
        using var first = new CancellationTokenSource();

        var firstCall = probe.GetAsync(client, first.Token);
        var secondCall = probe.GetAsync(client, CancellationToken.None);
        await first.CancelAsync();

        await FluentActions.Awaiting(() => firstCall).Should().ThrowAsync<OperationCanceledException>();
        reply.SetResult(BsonDocument.Parse("{ setName: 'rs0' }"));
        (await secondCall).Should().Be(AtomicBatchSupport.Available);
        (await probe.GetAsync(client, CancellationToken.None)).Should().Be(AtomicBatchSupport.Available);
        hellos.Should().Be(1);
        tokens.Should().ContainSingle().Which.CanBeCanceled.Should().BeFalse();
    }

    [Fact]
    public async Task MarkNotAvailable_OverridesTheCachedAnswer()
    {
        var probe = new DataSourceTopologyProbe((_, _) => Task.FromResult(BsonDocument.Parse("{ setName: 'rs0' }")));
        var client = new MongoClient("mongodb://localhost:1");
        (await probe.GetAsync(client, CancellationToken.None)).Should().Be(AtomicBatchSupport.Available);

        probe.MarkNotAvailable(client);

        (await probe.GetAsync(client, CancellationToken.None)).Should().Be(AtomicBatchSupport.NotAvailable);
    }

    [Fact]
    public async Task UnreachableServer_Throws_NothingCached()
    {
        var hellos = 0;
        var probe = Counting(() => hellos++);
        using var client = new MongoClient("mongodb://127.0.0.1:1/?serverSelectionTimeoutMS=300&connectTimeoutMS=300");

        var act = () => probe.GetAsync(client, CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>();
        await act.Should().ThrowAsync<TimeoutException>();
        hellos.Should().Be(2);
    }

    [Theory]
    [InlineData(251, "NoSuchTransaction", GatewayTransactionFailure.Timeout)]
    [InlineData(290, "TransactionExceededLifetimeLimitSeconds", GatewayTransactionFailure.Timeout)]
    [InlineData(257, "TransactionTooLarge", GatewayTransactionFailure.TooLarge)]
    [InlineData(0, "TransactionTooLargeForCache", GatewayTransactionFailure.TooLarge)]
    [InlineData(388, "TransactionTooLargeForCache", GatewayTransactionFailure.TooLarge)]
    [InlineData(20, "IllegalOperation", GatewayTransactionFailure.NotSupported)]
    [InlineData(112, "WriteConflict", GatewayTransactionFailure.Conflict)]
    public void Classify_ByCode(int code, string codeName, GatewayTransactionFailure expected) =>
        MongoGatewayTransactions.Classify(CommandError(code, codeName)).Should().Be(expected);

    /// <summary>A write during the transaction raises a write error, which has a code but no code name (#254 C6).</summary>
    [Theory]
    [InlineData(257, GatewayTransactionFailure.TooLarge)]
    [InlineData(388, GatewayTransactionFailure.TooLarge)]
    [InlineData(112, GatewayTransactionFailure.Conflict)]
    public void Classify_WriteFailure_ByCode(int code, GatewayTransactionFailure expected) =>
        MongoGatewayTransactions.Classify(WriteFailure(code)).Should().Be(expected);

    [Fact]
    public void Classify_WriteFailure_OtherCode_IsNotATransactionFailure() =>
        MongoGatewayTransactions.Classify(WriteFailure(11000)).Should().BeNull();

    [Fact]
    public void Classify_CodesWinOverTheTransientLabel() =>
        MongoGatewayTransactions.Classify(CommandError(251, "NoSuchTransaction", MongoGatewayTransactions.TransientTransactionErrorLabel))
            .Should().Be(GatewayTransactionFailure.Timeout);

    [Fact]
    public void Classify_TransientLabel_IsAConflict() =>
        MongoGatewayTransactions.Classify(CommandError(6, "HostUnreachable", MongoGatewayTransactions.TransientTransactionErrorLabel))
            .Should().Be(GatewayTransactionFailure.Conflict);

    [Fact]
    public void Classify_TheMessageIsNeverRead()
    {
        // A message that names a transaction failure but no code or label: not a transaction failure.
        MongoGatewayTransactions.Classify(new MongoException("Transaction too large; NoSuchTransaction; transactions not supported"))
            .Should().BeNull();
        MongoGatewayTransactions.Classify(CommandError(11000, "DuplicateKey")).Should().BeNull();
        MongoGatewayTransactions.Classify(new NotSupportedException("x")).Should().BeNull("only the driver's refusal to start a transaction is NotSupported");
        MongoGatewayTransactions.Classify(new InvalidOperationException()).Should().BeNull();
    }

    [Fact]
    public void Classify_AGatewayTransactionException_KeepsItsKind() =>
        MongoGatewayTransactions.Classify(new GatewayTransactionException(GatewayTransactionFailure.Conflict, "race"))
            .Should().Be(GatewayTransactionFailure.Conflict);
}

/// <summary>A standalone server (spec §12 Topology, C5): not available, and a transaction is refused as not supported.</summary>
[Collection("Mongo")]
public class StandaloneTopologyTests(MongoFixture fixture)
{
    [Fact]
    public async Task Standalone_IsNotAvailable()
    {
        var bed = new TransactionTestBed(fixture.CreateDatabase());

        (await bed.Transactions.CheckAtomicSupportAsync(CancellationToken.None)).Should().Be(AtomicBatchSupport.NotAvailable);
    }

    [Fact]
    public async Task Standalone_KnownToTheDriver_AtomicIsNotSupported_NothingWritten()
    {
        var bed = new TransactionTestBed(fixture.CreateDatabase());
        await bed.Transactions.CheckAtomicSupportAsync(CancellationToken.None);
        var calls = 0;

        var act = () => bed.Transactions.RunAtomicAsync(async _ =>
        {
            calls++;
            await bed.Engine().InsertAsync(Person(), Insert("x"));
            return 0;
        }, CancellationToken.None);

        var thrown = await act.Should().ThrowAsync<GatewayTransactionException>();
        thrown.Which.Kind.Should().Be(GatewayTransactionFailure.NotSupported);
        // The driver refuses to start a transaction on a server it knows is standalone (NotSupportedException).
        thrown.Which.InnerException.Should().BeOfType<NotSupportedException>();
        calls.Should().Be(0);
        bed.Count().Should().Be(0);
        bed.Queue.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Standalone_FreshClient_IsRefused_NotSupported_AndCached_NothingWritten()
    {
        // A client whose cluster has not connected yet. Depending on whether the driver already knows the server when
        // the transaction starts, either the driver refuses it (NotSupportedException, before any command) or the
        // server refuses the first transaction command with IllegalOperation (20); both are NotSupported.
        var settings = fixture.Client.Settings.Clone();
        settings.ApplicationName = "tx-fresh-" + Guid.NewGuid().ToString("N");
        using var freshClient = new MongoClient(settings);
        var db = freshClient.GetDatabase("db_" + Guid.NewGuid().ToString("N"));
        var hellos = 0;
        var bed = new TransactionTestBed(db, TopologyProbeTests.Counting(() => hellos++));
        var calls = 0;

        var act = () => bed.Transactions.RunAtomicAsync(async _ =>
        {
            calls++;
            await bed.Engine().InsertAsync(Person(), Insert("x"));
            return 0;
        }, CancellationToken.None);

        var thrown = await act.Should().ThrowAsync<GatewayTransactionException>();
        thrown.Which.Kind.Should().Be(GatewayTransactionFailure.NotSupported);
        thrown.Which.InnerException.Should().Match(e => e is NotSupportedException || (e is MongoCommandException && ((MongoCommandException)e).Code == 20));
        calls.Should().BeLessThanOrEqualTo(1, "never retried");
        (await bed.Transactions.CheckAtomicSupportAsync(CancellationToken.None)).Should().Be(AtomicBatchSupport.NotAvailable);
        hellos.Should().Be(0, "the refusal itself set the answer");
        bed.Count().Should().Be(0);
    }

    [Fact]
    public async Task Standalone_PinnedNonAtomicWork_Succeeds()
    {
        var bed = new TransactionTestBed(fixture.CreateDatabase());

        await bed.Transactions.RunPinnedAsync(async () =>
        {
            await bed.Engine().InsertAsync(Person(), Insert("x"));
            return 0;
        });

        bed.Count().Should().Be(1);
        bed.Queue.Items.Should().ContainSingle("outside a transaction the after-write work is enqueued at once, as today");
    }
}

/// <summary>A one-node replica set is available, asked once per client.</summary>
[Collection("MongoReplicaSet")]
public class ReplicaSetTopologyTests(MongoReplicaSetFixture fixture)
{
    [Fact]
    public async Task ReplicaSet_IsAvailable_HelloSentOnce()
    {
        var hellos = 0;
        var bed = new TransactionTestBed(fixture.CreateDatabase(), TopologyProbeTests.Counting(() => hellos++));

        (await bed.Transactions.CheckAtomicSupportAsync(CancellationToken.None)).Should().Be(AtomicBatchSupport.Available);
        (await bed.Transactions.RunPinnedAsync(() => bed.Transactions.CheckAtomicSupportAsync(CancellationToken.None)))
            .Should().Be(AtomicBatchSupport.Available);

        hellos.Should().Be(1);
    }
}
