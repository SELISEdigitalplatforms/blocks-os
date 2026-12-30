using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Tests.Infrastructure;
using DataGateway.DomainService.Tests.Transactions;
using DataGateway.Rest.Import;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests.Rest.Import;

/// <summary>
/// The import job end to end on a one-node replica set (spec #385 §6.3, §12): the real engine, its checks and the real
/// <see cref="MongoGatewayTransactions"/>. What the store holds afterwards, every error
/// collected and attributed, and the after-write work held until the commit (H3-H6, H9-H11, C1, C10, C11, C15, C16).
/// </summary>
[Collection("MongoReplicaSet")]
public sealed partial class DataImportJobReplicaSetTests(MongoReplicaSetFixture fixture) : IDisposable
{
    private readonly MongoReplicaSetFixture _fixture = fixture;
    private DataImportJobBed? _bed;

    private DataImportJobBed Bed => _bed ??= new DataImportJobBed(_fixture.CreateDatabase());

    public void Dispose() => ClearContext();

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex ItemIdRule();

    private static BsonDocument Row(string id, string name, bool deleted = false) =>
        new() { { "_id", id }, { "ItemId", id }, { "Name", name }, { "IsDeleted", deleted } };

    [Fact]
    public async Task Valid_file_is_inserted_in_one_transaction_with_generated_and_supplied_ItemIds_H3_H4()
    {
        Bed.Serve("""[{"Name":"A","Price":1},{"Name":"B","Price":2},{"ItemId":"p-9","Name":"C"}]""");

        var outcome = await Bed.RunAsync();

        outcome.Should().BeEquivalentTo(DataImportOutcome.Success(3));
        Bed.Count().Should().Be(3);
        var stored = Bed.Stored();
        stored.Select(d => d["Name"].AsString).Should().BeEquivalentTo(["A", "B", "C"]);
        stored.Single(d => d["Name"] == "C")["_id"].AsString.Should().Be("p-9");
        stored.Select(d => d["_id"].AsString).Should().OnlyContain(id => ItemIdRule().IsMatch(id));
        Bed.Tx.Sessions.CommitCalls.Should().Be(1);
        Bed.Logger.Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task A_UTF8_BOM_is_allowed()
    {
        Bed.Serve([.. new byte[] { 0xEF, 0xBB, 0xBF }, .. Encoding.UTF8.GetBytes("""[{"Name":"A"}]""")]);

        (await Bed.RunAsync()).IsSuccess.Should().BeTrue();
        Bed.Count().Should().Be(1);
    }

    [Fact]
    public async Task Change_events_are_queued_only_after_the_commit_H5()
    {
        Bed.Serve("""[{"Name":"A"},{"Name":"B"}]""");

        await Bed.RunAsync();

        Bed.Tx.Published.Should().BeEmpty("the after-write work waits for the commit");
        Bed.Tx.Queue.Items.Should().NotBeEmpty();
        await Bed.Tx.Queue.RunAllAsync();
        Bed.Tx.Published.Should().ContainSingle();
    }

    [Fact]
    public async Task Errors_in_several_records_are_all_reported_in_record_order_and_nothing_is_written_example2_C1()
    {
        await Bed.Coll().InsertOneAsync(Row("old-1", "Z"));
        Bed.Serve("""[{"Name":"A","Price":1},{"Nmae":"B"},{"Name":"C","Price":"x"},{"Name":"A","Price":4}]""");

        var outcome = await Bed.RunAsync();

        outcome.IsSuccess.Should().BeFalse();
        outcome.ErrorCode.Should().Be("VALIDATION_FAILED");
        outcome.ImportedCount.Should().Be(0);
        outcome.Errors.Select(e => (e.Record, e.Field, e.ValidationType)).Should().Equal(
            (1, "Name", "Unique"),
            (2, "Nmae", "UnknownField"),
            (3, "Price", "InvalidValue"),
            (4, "Name", "Unique"));
        outcome.Errors[1].Message.Should().StartWith("Unknown field 'Nmae'", "the REST reader's own message");
        outcome.Errors.Should().OnlyContain(e => !e.Message.StartsWith("Item ", StringComparison.Ordinal) && !e.Field!.StartsWith('['));
        Bed.Count().Should().Be(1, "nothing of the file was written");
        Bed.Tx.Sessions.Sessions.Should().Be(0, "no transaction is started for an invalid file");
    }

    [Fact]
    public async Task Every_record_error_is_collected_not_only_the_first_C13()
    {
        Bed.Serve("[" + string.Join(",", Enumerable.Range(0, 60).Select(i => $$"""{"Name":"n{{i}}","Price":"x"}""")) + "]");

        var outcome = await Bed.RunAsync();

        outcome.ErrorCode.Should().Be("VALIDATION_FAILED");
        outcome.Errors.Should().HaveCount(60);
        outcome.Errors.Select(e => e.Record).Should().Equal(Enumerable.Range(1, 60).Select(i => (int?)i));
        outcome.Errors.Should().OnlyContain(e => e.Field == "Price");
        Bed.Count().Should().Be(0);
    }

    [Fact]
    public async Task A_record_that_is_not_an_object_is_named()
    {
        Bed.Serve("""[{"Name":"A"},42]""");

        var outcome = await Bed.RunAsync();

        outcome.Errors.Should().ContainSingle().Which.Should().Be(
            new DataImportError(2, null, "Each record must be a JSON object.", "InvalidValue"));
    }

    [Fact]
    public async Task A_repeated_ItemId_is_an_error_on_every_repeat_after_the_first_example6()
    {
        Bed.Serve("""[{"ItemId":"p-1","Name":"A"},{"ItemId":"p-1","Name":"B"},{"ItemId":"p-1","Name":"C"}]""");

        var outcome = await Bed.RunAsync();

        outcome.Errors.Should().Equal(
            new DataImportError(2, "ItemId", "This ItemId appears more than once in the file.", "Unique"),
            new DataImportError(3, "ItemId", "This ItemId appears more than once in the file.", "Unique"));
        Bed.Count().Should().Be(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_ItemId_already_stored_even_soft_deleted_is_an_error_example6_C10(bool deleted)
    {
        await Bed.Coll().InsertOneAsync(Row("p-1", "Old", deleted));
        Bed.Serve("""[{"ItemId":"p-1","Name":"A"},{"Name":"B"}]""");

        var outcome = await Bed.RunAsync();

        outcome.Errors.Should().Equal(new DataImportError(1, "ItemId", "A record with this ItemId already exists.", "Unique"));
        Bed.Count().Should().Be(1);
    }

    [Fact]
    public async Task A_value_already_stored_in_a_unique_field_is_an_error()
    {
        await Bed.Coll().InsertOneAsync(Row("old-1", "A"));
        Bed.Serve("""[{"Name":"B"},{"Name":"A"}]""");

        var outcome = await Bed.RunAsync();

        outcome.Errors.Should().ContainSingle().Which.Should().Be(
            new DataImportError(2, "Name", "A record with the same value for 'Name' already exists.", "Unique"));
    }

    [Fact]
    public async Task A_reference_to_an_ItemId_supplied_in_the_same_file_is_valid_and_a_missing_one_is_named()
    {
        Bed.Serve("""[{"ItemId":"p-1","Name":"A"},{"Name":"B","ParentId":"p-1"}]""");
        (await Bed.RunAsync()).IsSuccess.Should().BeTrue();

        Bed.Serve("""[{"Name":"C"},{"Name":"D","ParentId":"nowhere-42"}]""");
        var outcome = await Bed.RunAsync();

        var error = outcome.Errors.Should().ContainSingle().Subject;
        (error.Record, error.Field, error.ValidationType).Should().Be((2, "ParentId", "Reference"));
        error.Message.Should().NotContain("nowhere-42");
        Bed.Count().Should().Be(2);
    }

    [Fact]
    public async Task A_competing_write_that_takes_a_unique_value_inside_the_transaction_fails_the_import_naming_the_record_C11()
    {
        var db = _fixture.CreateDatabase();
        var competing = db.GetCollection<BsonDocument>(DataImportJobBed.Collection);
        var bed = new DataImportJobBed(db, inner => InterceptingEngine.Before(inner,
            () => competing.InsertOneAsync(Row("other-1", "B"))));
        bed.Serve("""[{"Name":"A"},{"Name":"B"}]""");

        var outcome = await bed.RunAsync();

        outcome.ErrorCode.Should().Be("VALIDATION_FAILED");
        outcome.Errors.Should().ContainSingle().Which.Should().Be(
            new DataImportError(2, "Name", "A record with the same value for 'Name' already exists.", "Unique"));
        bed.Stored().Select(d => d["Name"].AsString).Should().Equal("B");
        bed.Tx.Queue.Items.Should().BeEmpty("nothing was committed, so no change event");
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"Name":"A"}""")]
    [InlineData("[]")]
    public async Task A_file_that_is_not_an_array_of_records_is_INVALID_FILE(string content)
    {
        Bed.Serve(content);

        (await Bed.RunAsync()).Should().BeEquivalentTo(DataImportOutcome.Failed("INVALID_FILE"));
    }

    [Fact]
    public async Task More_than_1000_records_is_INVALID_FILE_and_1000_import()
    {
        string File(int count) => "[" + string.Join(",", Enumerable.Range(0, count).Select(i => $$"""{"Name":"n{{i}}"}""")) + "]";
        Bed.Serve(File(1001));
        (await Bed.RunAsync()).ErrorCode.Should().Be("INVALID_FILE");

        Bed.Serve(File(1000));
        (await Bed.RunAsync()).Should().BeEquivalentTo(DataImportOutcome.Success(1000));
        Bed.Count().Should().Be(1000);
    }

    [Theory]
    [InlineData("FILE_NOT_FOUND", 404)]
    [InlineData("FILE_TOO_LARGE", 413)]
    public async Task A_file_that_cannot_be_read_ends_with_its_code(string code, int status)
    {
        Bed.Files.Setup(f => f.ReadAsync(DataImportJobBed.FileId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DataGateway.DomainService.Services.SchemaImportFileException(code, status));

        (await Bed.RunAsync()).Should().BeEquivalentTo(DataImportOutcome.Failed(code));
    }

    [Fact]
    public async Task A_schema_no_longer_live_when_the_job_runs_is_SCHEMA_NOT_LIVE()
    {
        Bed.Serve("""[{"Name":"A"}]""");
        Bed.Product = null;

        (await Bed.RunAsync()).Should().BeEquivalentTo(DataImportOutcome.Failed("SCHEMA_NOT_LIVE"));
    }

    [Fact]
    public async Task A_job_in_another_projects_context_is_refused_and_reads_nothing()
    {
        Bed.Serve("""[{"Name":"A"}]""");
        SetContext(userId: "u1", tenantId: "someone-else");

        var outcome = await Bed.Job().RunAsync(DataImportJobBed.Event());

        outcome.ErrorCode.Should().Be("IMPORT_FAILED");
        Bed.Files.Verify(f => f.ReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task The_job_writes_as_the_caller_with_root_access_and_restores_the_message_context_D4()
    {
        Bed.Serve("""[{"Name":"A"}]""");
        SetContext(userId: "u1", tenantId: DataImportJobBed.Tenant);

        await Bed.Job().RunAsync(DataImportJobBed.Event());

        var stored = Bed.Stored().Single();
        stored["CreatedBy"].AsString.Should().Be("u1");
        Blocks.Genesis.BlocksContext.GetContext()!.Impersonated.Should().BeFalse("the message's own context is back");
    }

    [Fact]
    public async Task The_request_log_records_the_import_as_a_REST_insertMany_T6()
    {
        using var activity = new Activity("import-test").SetIdFormat(ActivityIdFormat.W3C).Start();
        Bed.Serve("""[{"Name":"A"}]""");

        await Bed.RunAsync();

        var entry = activity.TagObjects.Where(t => t.Key == "GatewayOperation").Should().ContainSingle()
            .Which.Value.Should().BeOfType<Dictionary<string, object?>>().Subject;
        entry["Transport"].Should().Be("rest");
        entry["SchemaName"].Should().Be("insertManyProduct");
        entry["EntityName"].Should().Be("Product");
        entry["InAppRequest"].Should().Be(false);
    }

    [Fact]
    public async Task No_value_of_the_file_reaches_the_notification_C12()
    {
        const string marker = "E2E-SECRET-77";
        await Bed.Coll().InsertOneAsync(Row("old-1", marker));
        Bed.Serve($$"""
            [{"Name":"{{marker}}"},{"Name":"B","Price":"{{marker}}"},{"Name":"C","ParentId":"{{marker}}"},{"Name":"D","Bogus":"{{marker}}"}]
            """);

        var outcome = await Bed.RunAsync();

        outcome.ErrorCode.Should().Be("VALIDATION_FAILED");
        outcome.Errors.Select(e => e.Record).Should().Equal(1, 2, 3, 4);
        JsonSerializer.Serialize(DataImportNotification.Payload(DataImportJobBed.Event(), outcome)).Should().NotContain(marker);
    }

    [Theory]
    [InlineData("conflict", "TRANSACTION_CONFLICT")]
    [InlineData("timeout", "TRANSACTION_TIMEOUT")]
    [InlineData("too-large", "TRANSACTION_TOO_LARGE")]
    [InlineData("unknown", "TRANSACTION_OUTCOME_UNKNOWN")]
    public async Task A_failed_commit_ends_with_its_code_and_writes_nothing_C3_C16(string fault, string code)
    {
        Bed.Serve("""[{"Name":"A"},{"Name":"B"}]""");
        Exception error = fault switch
        {
            "conflict" => TransactionTestBed.CommandError(112, "WriteConflict", MongoGatewayTransactions.TransientTransactionErrorLabel),
            "timeout" => TransactionTestBed.CommandError(290, "TransactionExceededLifetimeLimitSeconds"),
            "too-large" => TransactionTestBed.CommandError(257, "TransactionTooLarge"),
            _ => TransactionTestBed.CommandError(50, "MaxTimeMSExpired", MongoGatewayTransactions.UnknownTransactionCommitResultLabel),
        };
        Bed.Tx.Sessions.CommitFault = _ => error;

        var outcome = await Bed.RunAsync();

        outcome.Should().BeEquivalentTo(DataImportOutcome.Failed(code));
        Bed.Tx.Queue.Items.Should().BeEmpty("no change event without a commit (252-D8)");
        if (fault != "unknown")
            Bed.Count().Should().Be(0);
    }
}
