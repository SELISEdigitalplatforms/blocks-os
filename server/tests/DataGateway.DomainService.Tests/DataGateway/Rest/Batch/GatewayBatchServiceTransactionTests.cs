using System.Diagnostics;
using System.Text.Json;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.Rest;
using DataGateway.Rest.Batch;
using DataGateway.Rest.Entities;
using DataGateway.Rest.Errors;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using static DataGateway.DomainService.Tests.Rest.BatchTestSupport;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests.Rest;

/// <summary>
/// The batch service over a mocked engine and <see cref="FakeGatewayTransactions"/>: the pre-checks, the mapping of
/// every transaction failure (spec §6.5, §6.8; C4–C7, C19, C20), the all-or-nothing and each-on-its-own result shapes,
/// and the batch's request-log entry (§6.7; H7, C14). The engine outcomes are the ones a store produces; the store
/// itself (and real rollbacks) are covered with the replica-set fixture.
/// </summary>
[Collection("ContextSerial")]
public class GatewayBatchServiceTransactionTests : IDisposable
{
    private readonly Mock<IEntityModelProvider> _models = new();
    private readonly Mock<IGatewayDataEngine> _engine = new(MockBehavior.Strict);
    private readonly FakeGatewayTransactions _transactions = new();
    private readonly ErrorRecordingLogger<GatewayBatchService> _logger = new();
    private readonly Activity _activity;
    private int _inserted;

    public GatewayBatchServiceTransactionTests()
    {
        var email = Field("Email");
        email.IsPIIData = true;
        Use(Schema(fields: [Field("ItemId"), Field("Name"), email]));
        Use(Schema(schemaName: "Note", collectionName: "Notes", fields: [Field("ItemId"), Field("Text")]));
        _engine.Setup(e => e.InsertAsync(It.IsAny<EntityModel>(), It.IsAny<InsertCommand>()))
            .ReturnsAsync(() => new ActionResponse { Acknowledged = true, ItemId = $"i{++_inserted}", TotalImpactedData = 1 });
        _engine.Setup(e => e.InsertManyAsync(It.IsAny<EntityModel>(), It.IsAny<InsertManyCommand>()))
            .ReturnsAsync((EntityModel _, InsertManyCommand c) => new BulkActionResponse
            {
                Acknowledged = true, TotalImpactedData = c.Records.Value.Count, ItemIds = c.Records.Value.Select(_ => $"m{++_inserted}").ToList(),
            });
        _activity = new Activity("batch-test").SetIdFormat(ActivityIdFormat.W3C).Start();
    }

    public void Dispose()
    {
        _activity.Dispose();
        ClearContext();
        GC.SuppressFinalize(this);
    }

    private void Use(SchemaDefinitionExtended schema) =>
        _models.Setup(m => m.GetAsync(Tenant, schema.SchemaName)).ReturnsAsync(new EntityModel(schema, null));

    private GatewayBatchService Service(RestLimits? limits = null) => new(
        _engine.Object,
        new GatewayOperationSteps(_models.Object, Resolver(), Principals(), Options.Create(limits ?? new RestLimits()),
            NullLogger<GatewayOperationSteps>.Instance),
        _transactions,
        _logger);

    private Task<RestResult> Run(string body, string? user = "u1", bool blocksKey = true) =>
        Service().RunAsync(Request(user, blocksKey: blocksKey), Json(body));

    private Dictionary<string, object?> LogEntry() =>
        _activity.TagObjects.Where(t => t.Key == "GatewayOperation").Should().ContainSingle()
            .Which.Value.Should().BeOfType<Dictionary<string, object?>>().Subject;

    private Dictionary<string, object?> BatchLog() =>
        LogEntry()["Batch"].Should().BeOfType<Dictionary<string, object?>>().Subject;

    private List<Dictionary<string, object?>> LogLines() =>
        ((List<object?>)BatchLog()["Operations"]!).Cast<Dictionary<string, object?>>().ToList();

    private const string TwoInsertsAndAThird = """
        { "operations": [
            { "id": "a", "op": "insert", "schema": "Person", "input": { "Name": "Ann" } },
            { "id": "b", "op": "insert", "schema": "Person", "input": { "Name": "Ben" } },
            { "op": "insert", "schema": "Note", "input": { "Text": "x" } }
        ] }
        """;

    /// <summary>The insert of the record named "Ben" (or "forbidden") fails with <paramref name="ex"/>, in every attempt.</summary>
    private void FailSecondInsertWith(Exception ex) =>
        _engine.Setup(e => e.InsertAsync(It.IsAny<EntityModel>(), It.IsAny<InsertCommand>()))
            .Returns((EntityModel _, InsertCommand command) => command.Record.Value.GetValueOrDefault("Name") is "Ben" or "forbidden"
                ? Task.FromException<ActionResponse>(ex)
                : Task.FromResult(new ActionResponse { Acknowledged = true, ItemId = $"i{++_inserted}", TotalImpactedData = 1 }));

    // ---- all or nothing: success ----

    [Fact]
    public async Task Atomic_AllSucceed_200_Committed_InOnePinnedTransaction()
    {
        var result = await Run(TwoInsertsAndAThird);

        result.StatusCode.Should().Be(200);
        var body = Body(result);
        body.GetProperty("success").GetBoolean().Should().BeTrue();
        body.GetProperty("atomic").GetBoolean().Should().BeTrue();
        body.TryGetProperty("errorCode", out _).Should().BeFalse();
        body.TryGetProperty("traceId", out _).Should().BeFalse();
        Statuses(body).Should().Equal("OK", "OK", "OK");
        Result(body, 0).GetProperty("itemId").GetString().Should().Be("i1");
        Result(body, 0).GetProperty("id").GetString().Should().Be("a");
        Result(body, 2).TryGetProperty("id", out _).Should().BeFalse();
        Result(body, 0).GetProperty("totalImpactedData").GetInt64().Should().Be(1);
        Result(body, 0).TryGetProperty("httpStatus", out _).Should().BeFalse();
        _transactions.PinnedRuns.Should().Be(1);
        _transactions.SupportChecks.Should().Be(1);
        _transactions.AtomicRuns.Should().Be(1);
    }

    [Fact]
    public async Task Atomic_ArrayInsert_AnswersItsItemIds_AndRefsUseThem()
    {
        var result = await Run("""
            { "operations": [
                { "id": "lines", "op": "insert", "schema": "Person", "input": [{ "Name": "a" }, { "Name": "b" }] },
                { "op": "insert", "schema": "Note", "input": { "Text": { "$ref": "lines.itemIds[1]" } } }
            ] }
            """);

        var body = Body(result);
        Result(body, 0).GetProperty("itemIds").EnumerateArray().Select(i => i.GetString()).Should().Equal("m1", "m2");
        Result(body, 0).GetProperty("totalImpactedData").GetInt64().Should().Be(2);
        _engine.Verify(e => e.InsertAsync(It.IsAny<EntityModel>(),
            It.Is<InsertCommand>(c => (string)c.Record.Value["Text"]! == "m2" && c.OperationName == "insertNote")));
    }

    // ---- all or nothing: an operation fails (C4) ----

    public static TheoryData<Exception, int, string> OperationFailures => new()
    {
        { new GatewayException("VALIDATION_ERROR", "Name is required.", [new GatewayFieldError("Name", "Name is required.", "Required")]), 400, "VALIDATION_ERROR" },
        { new GatewayException("VALIDATION_ERROR", "Name must be unique.", [new GatewayFieldError("Name", "taken", "Unique")]), 409, "VALIDATION_ERROR" },
        { new GatewayException("AUTH_NOT_AUTHENTICATED", "User is not authenticated."), 401, "AUTH_NOT_AUTHENTICATED" },
        { new GatewayException("FORBIDDEN", "Not allowed to write Name."), 403, "FORBIDDEN" },
        { new GatewayException("NOT_FOUND", "Gone."), 404, "NOT_FOUND" },
        { new TimeoutException("socket closed"), 500, "INTERNAL_ERROR" },
    };

    [Theory]
    [MemberData(nameof(OperationFailures))]
    public async Task Atomic_OperationFails_AnswersItsStatus_NamesIt_RestRolledBackOrNotRun(Exception failure, int status, string code)
    {
        FailSecondInsertWith(failure);

        var result = await Run(TwoInsertsAndAThird);

        result.StatusCode.Should().Be(status);
        var body = Body(result);
        body.GetProperty("success").GetBoolean().Should().BeFalse();
        body.GetProperty("errorCode").GetString().Should().Be(code);
        body.GetProperty("failedOperation").GetProperty("index").GetInt32().Should().Be(1);
        body.GetProperty("failedOperation").GetProperty("id").GetString().Should().Be("b");
        body.GetProperty("traceId").GetString().Should().NotBeNullOrEmpty();
        Statuses(body).Should().Equal("ROLLED_BACK", "FAILED", "NOT_RUN");
        Result(body, 0).EnumerateObject().Select(p => p.Name).Should().Equal("index", "id", "status");
        Result(body, 1).GetProperty("httpStatus").GetInt32().Should().Be(status);
        Result(body, 1).GetProperty("errorCode").GetString().Should().Be(code);
        Result(body, 1).GetProperty("message").GetString().Should().Be(body.GetProperty("message").GetString());
        _transactions.Attempts.Should().Be(1, "a refused operation is never retried");
        if (status == 500)
        {
            body.GetProperty("message").GetString().Should().NotContain("socket", "no exception text reaches the caller");
            _logger.Errors.Should().ContainSingle();
        }
        else
        {
            _logger.Errors.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task Atomic_ValidationFailure_CarriesTheOperationsFieldErrors()
    {
        FailSecondInsertWith(new GatewayException("VALIDATION_ERROR", "Qty is required.", [new GatewayFieldError("[1].Qty", "Qty is required.", "Required")]));

        var body = Body(await Run(TwoInsertsAndAThird));

        var error = body.GetProperty("fieldErrors").EnumerateArray().Should().ContainSingle().Subject;
        error.GetProperty("field").GetString().Should().Be("[1].Qty");
        error.GetProperty("validationType").GetString().Should().Be("Required");
        Result(body, 1).GetProperty("fieldErrors").GetRawText().Should().Be(body.GetProperty("fieldErrors").GetRawText());
    }

    [Fact]
    public async Task Atomic_ReaderRefusal_IsTheOperations400_BeforeTheEngine()
    {
        var result = await Run("""
            { "operations": [
                { "op": "insert", "schema": "Person", "input": { "Name": "Ann" } },
                { "id": "bad", "op": "insert", "schema": "Person", "input": { "Nope": 1 } }
            ] }
            """);

        result.StatusCode.Should().Be(400);
        var body = Body(result);
        body.GetProperty("errorCode").GetString().Should().Be("VALIDATION_ERROR");
        body.GetProperty("fieldErrors")[0].GetProperty("field").GetString().Should().Be("Nope");
        Statuses(body).Should().Equal("ROLLED_BACK", "FAILED");
        _engine.Verify(e => e.InsertAsync(It.IsAny<EntityModel>(), It.IsAny<InsertCommand>()), Times.Once);
    }

    [Fact]
    public async Task Atomic_ZeroMatchUpdate_404NotFound_WithTheEnginesMessage()
    {
        const string message = "No data found to UPDATE or you don't have permission to UPDATE this record.";
        _engine.Setup(e => e.UpdateManyAsync(It.IsAny<EntityModel>(), It.IsAny<UpdateManyCommand>()))
            .ReturnsAsync(new NotFoundActionResponse { Acknowledged = false, Message = message });

        var result = await Run("""
            { "operations": [
                { "id": "a", "op": "insert", "schema": "Person", "input": { "Name": "n1" } },
                { "id": "u", "op": "update", "schema": "Person", "where": { "Name": { "eq": "none" } }, "input": { "Name": "x" } },
                { "op": "insert", "schema": "Person", "input": { "Name": "n2" } }
            ] }
            """);

        result.StatusCode.Should().Be(404);
        var body = Body(result);
        body.GetProperty("errorCode").GetString().Should().Be("NOT_FOUND");
        body.GetProperty("message").GetString().Should().Be(message);
        body.GetProperty("failedOperation").GetRawText().Should().Be("""{"index":1,"id":"u"}""");
        Statuses(body).Should().Equal("ROLLED_BACK", "FAILED", "NOT_RUN");
        Result(body, 1).GetProperty("httpStatus").GetInt32().Should().Be(404);
        Result(body, 1).TryGetProperty("fieldErrors", out _).Should().BeFalse();
        Result(body, 1).TryGetProperty("totalImpactedData", out _).Should().BeFalse();
        _engine.Verify(e => e.UpdateManyAsync(It.IsAny<EntityModel>(), It.Is<UpdateManyCommand>(c => c.BoundByReadRules && c.OperationName == "updateManyPerson")));

        // The log: a 0-match 404 is a bad request with code NOT_FOUND, nothing saved.
        var entry = LogEntry();
        entry["ResponseStatus"].Should().Be("failed");
        entry["FailureKind"].Should().Be(GatewayFailureKind.BadRequest);
        entry["FailureCode"].Should().Be("NOT_FOUND");
        entry["DocumentCount"].Should().Be(0);
        BatchLog()["Outcome"].Should().Be("rolled_back");
        LogLines().Select(l => l["Status"]).Should().Equal("ROLLED_BACK", "FAILED", "NOT_RUN");
        LogLines().Select(l => l["RowsAffected"]).Should().Equal(0L, 0L, 0L);
    }

    [Fact]
    public async Task Atomic_ZeroMatchSoftDelete_404()
    {
        _engine.Setup(e => e.DeleteManyAsync(It.IsAny<EntityModel>(), It.IsAny<DeleteManyCommand>()))
            .ReturnsAsync(new NotFoundActionResponse { Acknowledged = false, Message = "No data found to DELETE or you don't have permission to DELETE this record." });

        var result = await Run("""
            { "operations": [
                { "op": "insert", "schema": "Person", "input": { "Name": "n1" } },
                { "op": "delete", "schema": "Person", "where": { "Name": { "eq": "none" } } }
            ] }
            """);

        result.StatusCode.Should().Be(404);
        Statuses(Body(result)).Should().Equal("ROLLED_BACK", "FAILED");
        _engine.Verify(e => e.DeleteManyAsync(It.IsAny<EntityModel>(), It.Is<DeleteManyCommand>(c => !c.HardDelete && c.BoundByReadRules)));
    }

    [Fact]
    public async Task StopOnError_WithAtomic_ChangesNothing()
    {
        // H15: accepted and ignored.
        FailSecondInsertWith(new GatewayException("FORBIDDEN", "No."));
        var without = Body(await Run(TwoInsertsAndAThird)).GetProperty("results").GetRawText();
        _inserted = 0;
        FailSecondInsertWith(new GatewayException("FORBIDDEN", "No."));

        var with = Body(await Run(TwoInsertsAndAThird.Replace("{ \"operations\"", "{ \"stopOnError\": true, \"operations\""))).GetProperty("results").GetRawText();

        with.Should().Be(without);
    }

    // ---- all or nothing: the transaction fails (C6, C7, C19, C20) ----

    [Theory]
    [InlineData(GatewayTransactionFailure.Timeout, 408, "TRANSACTION_TIMEOUT")]
    [InlineData(GatewayTransactionFailure.TooLarge, 413, "TRANSACTION_TOO_LARGE")]
    public async Task Atomic_LifetimeOrSize_WhileAnOperationRuns_NamesIt_NoRetry(GatewayTransactionFailure kind, int status, string code)
    {
        FailSecondInsertWith(new GatewayTransactionException(kind, "store says no"));

        var result = await Run(TwoInsertsAndAThird);

        result.StatusCode.Should().Be(status);
        var body = Body(result);
        body.GetProperty("errorCode").GetString().Should().Be(code);
        body.GetProperty("message").GetString().Should().NotContain("store says no");
        body.GetProperty("failedOperation").GetProperty("index").GetInt32().Should().Be(1);
        Statuses(body).Should().Equal("ROLLED_BACK", "FAILED", "NOT_RUN");
        Result(body, 1).GetProperty("httpStatus").GetInt32().Should().Be(status);
        Result(body, 1).GetProperty("errorCode").GetString().Should().Be(code);
        _transactions.Attempts.Should().Be(1);
    }

    [Fact]
    public async Task Atomic_ConflictEveryTime_409_AfterThreeRetries_ResultsFromTheLastAttempt()
    {
        FailSecondInsertWith(new GatewayTransactionException(GatewayTransactionFailure.Conflict, "write conflict"));

        var result = await Run(TwoInsertsAndAThird);

        result.StatusCode.Should().Be(409);
        var body = Body(result);
        body.GetProperty("errorCode").GetString().Should().Be("TRANSACTION_CONFLICT");
        Statuses(body).Should().Equal("ROLLED_BACK", "FAILED", "NOT_RUN");
        _transactions.Attempts.Should().Be(4);
        BatchLog()["Attempts"].Should().Be(4);
        BatchLog()["Outcome"].Should().Be("rolled_back");
    }

    [Fact]
    public async Task Atomic_ConflictOnce_ThenCommits_200_WithTheSecondAttemptsIds()
    {
        var conflicted = false;
        _engine.Setup(e => e.InsertAsync(It.IsAny<EntityModel>(), It.IsAny<InsertCommand>()))
            .Returns(() =>
            {
                _inserted++;
                if (!conflicted && _inserted == 2)
                {
                    conflicted = true;
                    return Task.FromException<ActionResponse>(new GatewayTransactionException(GatewayTransactionFailure.Conflict, "write conflict"));
                }
                return Task.FromResult(new ActionResponse { Acknowledged = true, ItemId = $"i{_inserted}" });
            });

        var result = await Run(TwoInsertsAndAThird);

        result.StatusCode.Should().Be(200);
        var body = Body(result);
        Statuses(body).Should().Equal("OK", "OK", "OK");
        Result(body, 0).GetProperty("itemId").GetString().Should().Be("i3", "results are the last attempt's: a retry makes new ItemIds");
        BatchLog()["Attempts"].Should().Be(2);
        BatchLog()["Outcome"].Should().Be("committed");
        LogEntry()["ResponseStatus"].Should().Be("success");
    }

    [Fact]
    public async Task Atomic_ConflictAtCommit_409_EverythingRolledBack_NoOperationNamed()
    {
        _transactions.CommitFailure = new GatewayTransactionException(GatewayTransactionFailure.Conflict, "commit conflict");

        var result = await Run(TwoInsertsAndAThird);

        result.StatusCode.Should().Be(409);
        var body = Body(result);
        body.TryGetProperty("failedOperation", out _).Should().BeFalse();
        Statuses(body).Should().Equal("ROLLED_BACK", "ROLLED_BACK", "ROLLED_BACK");
    }

    [Fact]
    public async Task Atomic_CommitOutcomeUnknown_500_Example11()
    {
        _transactions.CommitFailure = new GatewayTransactionException(GatewayTransactionFailure.CommitUnknown, "UnknownTransactionCommitResult x4");

        var result = await Run("""
            { "operations": [
                { "op": "insert", "schema": "Person", "input": { "Name": "a" } },
                { "op": "insert", "schema": "Person", "input": { "Name": "b" } }
            ] }
            """);

        result.StatusCode.Should().Be(500);
        var body = Body(result);
        body.EnumerateObject().Select(p => p.Name).Should().Equal("success", "atomic", "errorCode", "message", "traceId");
        body.GetProperty("success").GetBoolean().Should().BeFalse();
        body.GetProperty("atomic").GetBoolean().Should().BeTrue();
        body.GetProperty("errorCode").GetString().Should().Be("TRANSACTION_OUTCOME_UNKNOWN");
        body.GetProperty("message").GetString().Should().Be("The batch's outcome is unknown; check the data before retrying.");
        _logger.Errors.Should().ContainSingle().Which.Exception.Should().BeSameAs(_transactions.CommitFailure);
        _transactions.Attempts.Should().Be(1, "never retried as a batch");

        var entry = LogEntry();
        entry["ResponseStatus"].Should().Be("failed");
        entry["FailureKind"].Should().Be(GatewayFailureKind.Unhandled);
        entry["FailureCode"].Should().Be("TRANSACTION_OUTCOME_UNKNOWN");
        entry["DocumentCount"].Should().Be(0);
        BatchLog()["Outcome"].Should().Be("unknown");
        BatchLog()["Attempts"].Should().Be(1);
        LogLines().Select(l => l["Status"]).Should().Equal("OK", "OK");
        LogLines().Select(l => l["RowsAffected"]).Should().Equal(0L, 0L);
    }

    [Fact]
    public async Task Atomic_TransactionsRefused_501_NoResults()
    {
        _transactions.CommitFailure = new GatewayTransactionException(GatewayTransactionFailure.NotSupported, "IllegalOperation");

        var result = await Run(TwoInsertsAndAThird);

        result.StatusCode.Should().Be(501);
        var body = Body(result);
        body.GetProperty("errorCode").GetString().Should().Be("ATOMIC_NOT_SUPPORTED");
        body.TryGetProperty("results", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Atomic_Standalone_501_ExactMessage_NothingRuns_NonAtomic200()
    {
        _transactions.Support = AtomicBatchSupport.NotAvailable;

        var refused = await Run(TwoInsertsAndAThird);

        refused.StatusCode.Should().Be(501);
        var body = Body(refused);
        body.GetProperty("errorCode").GetString().Should().Be("ATOMIC_NOT_SUPPORTED");
        body.GetProperty("message").GetString().Should().Be(
            "all-or-nothing needs a replica set; send atomic: false, or run your MongoDB as a replica set");
        body.GetProperty("traceId").GetString().Should().NotBeNullOrEmpty();
        body.TryGetProperty("results", out _).Should().BeFalse();
        body.TryGetProperty("failedOperation", out _).Should().BeFalse();
        _engine.Verify(e => e.InsertAsync(It.IsAny<EntityModel>(), It.IsAny<InsertCommand>()), Times.Never);
        _transactions.AtomicRuns.Should().Be(0);
        BatchLog()["Outcome"].Should().Be("refused");

        var allowed = await Run(TwoInsertsAndAThird.Replace("{ \"operations\"", "{ \"atomic\": false, \"operations\""));

        allowed.StatusCode.Should().Be(200);
        _transactions.SupportChecks.Should().Be(1, "a batch that is not all-or-nothing does not ask");
    }

    [Fact]
    public async Task Atomic_SourceUnreachable_500InternalError_NoResults()
    {
        _transactions.SupportFailure = new TimeoutException("server selection timed out: mongodb://secret@host");

        var result = await Run(TwoInsertsAndAThird);

        result.StatusCode.Should().Be(500);
        var body = Body(result);
        body.GetProperty("errorCode").GetString().Should().Be("INTERNAL_ERROR");
        body.GetProperty("message").GetString().Should().NotContain("mongodb");
        body.TryGetProperty("results", out _).Should().BeFalse();
        body.TryGetProperty("failedOperation", out _).Should().BeFalse();
        _logger.Errors.Should().ContainSingle();
    }

    // ---- each on its own (C8) ----

    [Fact]
    public async Task NonAtomic_Failure_207_DependencyFailedTransitively_OthersRun()
    {
        FailSecondInsertWith(new GatewayException("FORBIDDEN", "No write."));
        _inserted = 0;
        var result = await Run("""
            { "atomic": false, "operations": [
                { "id": "x", "op": "insert", "schema": "Person", "input": { "Name": "ok" } },
                { "id": "order", "op": "insert", "schema": "Person", "input": { "Name": "forbidden" } },
                { "id": "lines", "op": "insert", "schema": "Note", "input": { "Text": { "$ref": "order.itemId" } } },
                { "op": "insert", "schema": "Note", "input": { "Text": { "$ref": "lines.itemId" } } },
                { "op": "insert", "schema": "Note", "input": { "Text": { "$ref": "x.itemId" } } }
            ] }
            """);

        result.StatusCode.Should().Be(207);
        var body = Body(result);
        body.GetProperty("success").GetBoolean().Should().BeFalse();
        body.GetProperty("atomic").GetBoolean().Should().BeFalse();
        body.TryGetProperty("errorCode", out _).Should().BeFalse();
        Statuses(body).Should().Equal("OK", "FAILED", "DEPENDENCY_FAILED", "DEPENDENCY_FAILED", "OK");
        Result(body, 1).GetProperty("httpStatus").GetInt32().Should().Be(403);
        Result(body, 2).GetProperty("httpStatus").GetInt32().Should().Be(424);
        Result(body, 2).GetProperty("errorCode").GetString().Should().Be("DEPENDENCY_FAILED");
        Result(body, 2).GetProperty("message").GetString().Should().Be("Operation 'order' that this operation references did not succeed.");
        Result(body, 3).GetProperty("message").GetString().Should().Be("Operation 'lines' that this operation references did not succeed.");
        Result(body, 0).TryGetProperty("httpStatus", out _).Should().BeFalse();
        _transactions.AtomicRuns.Should().Be(0);
        _transactions.SupportChecks.Should().Be(0);
        _transactions.PinnedRuns.Should().Be(1);

        var entry = LogEntry();
        entry["ResponseStatus"].Should().Be("failed");
        entry["FailureKind"].Should().Be(GatewayFailureKind.Authorization);
        entry["FailureCode"].Should().Be("FORBIDDEN");
        entry["FailureMessage"].Should().Be("3 of 5 operations failed");
        entry["DocumentCount"].Should().Be(2);
        BatchLog()["Outcome"].Should().Be("partial");
        BatchLog()["Atomic"].Should().Be(false);
    }

    [Fact]
    public async Task NonAtomic_StopOnError_LaterOperationsNotRun()
    {
        FailSecondInsertWith(new GatewayException("FORBIDDEN", "No write."));

        var result = await Run(TwoInsertsAndAThird.Replace("{ \"operations\"", "{ \"atomic\": false, \"stopOnError\": true, \"operations\""));

        result.StatusCode.Should().Be(207);
        var body = Body(result);
        Statuses(body).Should().Equal("OK", "FAILED", "NOT_RUN");
        Result(body, 2).EnumerateObject().Select(p => p.Name).Should().Equal("index", "status");
    }

    [Fact]
    public async Task NonAtomic_UnexpectedFailure_IsThatOperations500_AndTheRestRuns()
    {
        FailSecondInsertWith(new TimeoutException("socket"));

        var result = await Run(TwoInsertsAndAThird.Replace("{ \"operations\"", "{ \"atomic\": false, \"operations\""));

        result.StatusCode.Should().Be(207);
        var body = Body(result);
        Statuses(body).Should().Equal("OK", "FAILED", "OK");
        Result(body, 1).GetProperty("errorCode").GetString().Should().Be("INTERNAL_ERROR");
        _logger.Errors.Should().ContainSingle();
    }

    [Fact]
    public async Task NonAtomic_AllSucceed_200_Completed()
    {
        var result = await Run(TwoInsertsAndAThird.Replace("{ \"operations\"", "{ \"atomic\": false, \"operations\""));

        result.StatusCode.Should().Be(200);
        Body(result).GetProperty("success").GetBoolean().Should().BeTrue();
        BatchLog()["Outcome"].Should().Be("completed");
        LogEntry()["DocumentCount"].Should().Be(3);
    }

    // ---- pre-checks through the service (C1–C3) ----

    [Fact]
    public async Task InvalidBatch_400_NoResults_NothingRuns()
    {
        var result = await Run("""{ "operations": [{ "op": "Insert", "schema": "Person", "input": { "Name": "Ann", "Email": "ann@example.com" } }] }""");

        result.StatusCode.Should().Be(400);
        var body = Body(result);
        body.GetProperty("errorCode").GetString().Should().Be("INVALID_BATCH");
        body.GetProperty("fieldErrors")[0].GetProperty("field").GetString().Should().Be("operations[0].op");
        body.GetProperty("fieldErrors")[0].GetProperty("validationType").GetString().Should().Be("InvalidValue");
        body.GetProperty("failedOperation").GetProperty("index").GetInt32().Should().Be(0);
        body.TryGetProperty("results", out _).Should().BeFalse();
        _transactions.PinnedRuns.Should().Be(0);
        _models.Verify(m => m.GetAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never, "no schema is read before the access gate");

        // The refused entry masks the whole body: no schema was loaded.
        var entry = LogEntry();
        entry["SchemaName"].Should().Be("batch");
        entry["FailureKind"].Should().Be(GatewayFailureKind.BadRequest);
        entry["FailureCode"].Should().Be("INVALID_BATCH");
        var query = entry["OperationQuery"].Should().BeOfType<string>().Subject;
        query.Should().StartWith("POST /api/data/gateway:batch\n");
        query.Should().NotContain("Ann").And.NotContain("ann@example.com").And.NotContain("Person");
        BatchLog()["Outcome"].Should().Be("refused");
        BatchLog()["Attempts"].Should().Be(0);
        LogLines().Should().BeEmpty();
    }

    [Fact]
    public async Task InvalidRef_400_NoResults()
    {
        var result = await Run("""
            { "operations": [
                { "op": "insert", "schema": "Person", "input": { "Name": { "$ref": "x.itemId" } } },
                { "id": "x", "op": "insert", "schema": "Person", "input": {} }
            ] }
            """);

        result.StatusCode.Should().Be(400);
        var body = Body(result);
        body.GetProperty("errorCode").GetString().Should().Be("INVALID_REF");
        body.GetProperty("fieldErrors")[0].GetProperty("field").GetString().Should().Be("operations[0].input.Name");
        body.GetProperty("failedOperation").GetRawText().Should().Be("""{"index":0}""");
        body.TryGetProperty("results", out _).Should().BeFalse();
        _transactions.PinnedRuns.Should().Be(0);
    }

    [Fact]
    public async Task UnknownSchema_404_SignedIn_401_Anonymous_NamingTheOperation()
    {
        const string body = """
            { "operations": [
                { "op": "insert", "schema": "Person", "input": { "Name": "Ann", "Email": "ann@example.com" } },
                { "id": "n", "op": "insert", "schema": "Nope", "input": { "Text": "secret text" } }
            ] }
            """;

        var signedIn = await Run(body);
        var anonymous = await Run(body, user: null);

        signedIn.StatusCode.Should().Be(404);
        Body(signedIn).GetProperty("errorCode").GetString().Should().Be("NOT_FOUND");
        Body(signedIn).GetProperty("failedOperation").GetRawText().Should().Be("""{"index":1,"id":"n"}""");
        Body(signedIn).TryGetProperty("results", out _).Should().BeFalse();
        anonymous.StatusCode.Should().Be(401);
        Body(anonymous).GetProperty("errorCode").GetString().Should().Be("AUTH_NOT_AUTHENTICATED");
        _transactions.PinnedRuns.Should().Be(0);
    }

    [Fact]
    public async Task UnknownSchema_LogMasksPerOperation_AllValuesOfTheUnknownOne()
    {
        await Run("""
            { "operations": [
                { "op": "insert", "schema": "Person", "input": { "Name": "Ann Example", "Email": "ann@example.com" } },
                { "op": "insert", "schema": "Nope", "input": { "Text": "secret text" } }
            ] }
            """);

        var query = (string)LogEntry()["OperationQuery"]!;
        query.Should().Contain("Ann Example", "Name is not personal data");
        query.Should().NotContain("ann@example.com").And.Contain(LogMasking.MaskText("ann@example.com"));
        query.Should().NotContain("secret text", "every value of an operation on an unknown schema is masked");
        query.Should().Contain("\"schema\":\"Nope\"");
    }

    [Fact]
    public async Task EachDistinctSchema_IsLoadedOnce()
    {
        await Run(TwoInsertsAndAThird);

        _models.Verify(m => m.GetAsync(Tenant, "Person"), Times.Once);
        _models.Verify(m => m.GetAsync(Tenant, "Note"), Times.Once);
    }

    [Fact]
    public async Task NoBlocksKey_401Problem_AsTheSingleRoutes()
    {
        var result = await Run(TwoInsertsAndAThird, blocksKey: false);

        result.StatusCode.Should().Be(401);
        result.Body.Should().BeOfType<GatewayProblem>().Which.Code.Should().Be("AUTH_NOT_AUTHENTICATED");
        LogEntry()["FailureKind"].Should().Be(GatewayFailureKind.Authentication);
        BatchLog()["Outcome"].Should().Be("refused");
    }

    // ---- the log entry (H7, C14) ----

    [Fact]
    public async Task Committed_LogsOneBatchEntry_WithLinesAndNoStoreDetails()
    {
        // The engine fills its per-operation fields; the batch entry resets them.
        _engine.Setup(e => e.InsertAsync(It.IsAny<EntityModel>(), It.IsAny<InsertCommand>()))
            .ReturnsAsync(() =>
            {
                var operation = GatewayOperationActivity.GetOrCreate(Activity.Current);
                operation.SchemaName = "insertPerson";
                operation.EntityName = "Person";
                operation.CollectionName = "Persons";
                operation.MongoQuery = "{ insert: 1 }";
                operation.DocumentCount = 1;
                GatewayOperationActivity.MarkFailed(Activity.Current, GatewayFailureKind.Validation, "earlier attempt", "VALIDATION_ERROR");
                return new ActionResponse { Acknowledged = true, ItemId = $"i{++_inserted}" };
            });

        await Run("""
            { "operations": [
                { "id": "a", "op": "insert", "schema": "Person", "input": { "Name": "Ann", "Email": "ann@example.com" } },
                { "op": "insert", "schema": "Person", "input": { "Name": "Ben" } }
            ] }
            """);

        var entry = LogEntry();
        entry["Transport"].Should().Be("rest");
        entry["SchemaName"].Should().Be("batch");
        entry["OperationType"].Should().Be("mutation");
        entry["EntityName"].Should().Be(string.Empty);
        entry["CollectionName"].Should().Be(string.Empty);
        entry["MongoQuery"].Should().Be(string.Empty);
        entry["DocumentCount"].Should().Be(2);
        entry["ResponseStatus"].Should().Be("success");
        entry["FailureKind"].Should().Be(string.Empty);
        entry["FailureCode"].Should().Be(string.Empty);
        ((string)entry["OperationQuery"]!).Should().NotContain("ann@example.com").And.Contain("Ben");

        var batch = BatchLog();
        batch["Atomic"].Should().Be(true);
        batch["Outcome"].Should().Be("committed");
        batch["Attempts"].Should().Be(1);
        var lines = LogLines();
        lines.Should().HaveCount(2);
        lines[0].Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["Index"] = 0, ["Id"] = "a", ["Schema"] = "Person", ["Op"] = "insert", ["Status"] = "OK", ["RowsAffected"] = 1L,
        });
        lines[1]["Id"].Should().BeNull();
    }

    [Fact]
    public async Task OperationQuery_IsCappedAt8192Characters()
    {
        var name = new string('n', 9000);

        await Run($$"""{ "operations": [{ "op": "insert", "schema": "Person", "input": { "Name": "{{name}}" } }] }""");

        ((string)LogEntry()["OperationQuery"]!).Length.Should().Be(8192);
    }

    // ---- upsert, update and delete mapping ----

    [Fact]
    public async Task Upsert_WithARefItemId_CallsUpsertWithTheReferencedId_AndAnswersCreated()
    {
        _engine.Setup(e => e.UpsertAsync(It.IsAny<EntityModel>(), It.IsAny<UpsertCommand>()))
            .ReturnsAsync((EntityModel _, UpsertCommand c) => new UpsertResult(new ActionResponse { Acknowledged = true, ItemId = c.ItemId }, c.ItemId == "e-1" && _inserted++ == 0));

        var result = await Run("""
            { "operations": [
                { "id": "a", "op": "upsert", "schema": "Person", "itemId": "e-1", "input": { "Name": "x" } },
                { "op": "upsert", "schema": "Person", "itemId": { "$ref": "a.itemId" }, "input": { "Name": "y", "ItemId": "e-1" } }
            ] }
            """);

        result.StatusCode.Should().Be(200);
        var body = Body(result);
        Result(body, 0).GetProperty("itemId").GetString().Should().Be("e-1");
        Result(body, 0).GetProperty("created").GetBoolean().Should().BeTrue();
        Result(body, 1).GetProperty("created").GetBoolean().Should().BeFalse();
        Result(body, 1).GetProperty("totalImpactedData").GetInt64().Should().Be(1);
        _engine.Verify(e => e.UpsertAsync(It.IsAny<EntityModel>(), It.Is<UpsertCommand>(c => c.ItemId == "e-1" && c.OperationName == "upsertPerson")), Times.Exactly(2));
    }

    [Fact]
    public async Task Upsert_BodyItemIdThatDiffers_IsTheOperations400_AsOnPut()
    {
        var result = await Run("""{ "operations": [{ "op": "upsert", "schema": "Person", "itemId": "e-1", "input": { "ItemId": "e-2" } }] }""");

        result.StatusCode.Should().Be(400);
        Body(result).GetProperty("fieldErrors")[0].GetProperty("field").GetString().Should().Be("ItemId");
    }

    [Fact]
    public async Task UpdateAndDelete_WithARefInTheWhere_RunBoundByReadRules_WithTheSubstitutedId()
    {
        _engine.Setup(e => e.UpdateManyAsync(It.IsAny<EntityModel>(), It.IsAny<UpdateManyCommand>()))
            .ReturnsAsync(new ActionResponse { Acknowledged = true, TotalImpactedData = 1 });
        _engine.Setup(e => e.DeleteManyAsync(It.IsAny<EntityModel>(), It.IsAny<DeleteManyCommand>()))
            .ReturnsAsync(new ActionResponse { Acknowledged = true, TotalImpactedData = 3 });

        var result = await Run("""
            { "operations": [
                { "id": "a", "op": "insert", "schema": "Person", "input": { "Name": "Ann" } },
                { "op": "update", "schema": "Person", "where": { "ItemId": { "eq": { "$ref": "a.itemId" } } }, "input": { "Name": { "$ref": "a.itemId" } } },
                { "op": "delete", "schema": "Person", "where": { "Name": { "eq": "old" } }, "hardDelete": true }
            ] }
            """);

        result.StatusCode.Should().Be(200);
        Statuses(Body(result)).Should().Equal("OK", "OK", "OK");
        Result(Body(result), 2).GetProperty("totalImpactedData").GetInt64().Should().Be(3);
        _engine.Verify(e => e.UpdateManyAsync(It.IsAny<EntityModel>(), It.Is<UpdateManyCommand>(c =>
            c.BoundByReadRules
            && (string)((IReadOnlyDictionary<string, object?>)c.Where!.Root["ItemId"]!)["eq"]! == "i1"
            && (string)c.Changes.Value["Name"]! == "i1")));
        _engine.Verify(e => e.DeleteManyAsync(It.IsAny<EntityModel>(), It.Is<DeleteManyCommand>(c => c.HardDelete && c.BoundByReadRules)));
    }

    [Fact]
    public async Task Where_WithAnUnknownField_IsTheOperations400_ReadAfterTheAccessGate()
    {
        var result = await Run("""{ "operations": [{ "op": "delete", "schema": "Person", "where": { "Nope": { "eq": "a" } } }] }""");

        result.StatusCode.Should().Be(400);
        var body = Body(result);
        body.GetProperty("errorCode").GetString().Should().Be("VALIDATION_ERROR");
        Statuses(body).Should().Equal("FAILED");
    }

    [Fact]
    public async Task AccessGate_RefusesAnAnonymousWrite_401_BeforeTheBodyIsRead()
    {
        Use(Schema(schemaName: "Private", collectionName: "Privates", write: SchemaAccessLevel.User, fields: [Field("Name")]));

        var result = await Run("""{ "operations": [{ "op": "insert", "schema": "Private", "input": { "Nope": 1 } }] }""", user: null);

        result.StatusCode.Should().Be(401);
        Statuses(Body(result)).Should().Equal("FAILED");
        Result(Body(result), 0).GetProperty("errorCode").GetString().Should().Be("AUTH_NOT_AUTHENTICATED");
    }
}
