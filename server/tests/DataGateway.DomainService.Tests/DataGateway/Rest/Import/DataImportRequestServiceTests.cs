using Blocks.Genesis;
using Blocks.TestSupport;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Services;
using DataGateway.Rest.Entities;
using DataGateway.Rest.Import;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Moq;
using static DataGateway.DomainService.Tests.Rest.BatchTestSupport;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests.Rest.Import;

/// <summary>
/// <c>POST schema-exchange/import-data</c> (spec #385 §6.1) row by row: the check order, nothing queued on any failure,
/// the 200 body and the queued event's values (H1, H2, H13, C2, C4-C7, C9; D25).
/// </summary>
public sealed class DataImportRequestServiceTests : IDisposable
{
    private const string FileId = "8c1f6a52-2d4e-4f0b-9d55-3e7b1c9a0f11";

    private readonly Mock<IEntityModelProvider> _models = new();
    private readonly Mock<IDataImportFileReader> _files = new();
    private readonly FakeGatewayTransactions _transactions = new();
    private readonly Mock<IMessageClient> _messages = new();
    private readonly ErrorRecordingLogger<DataImportRequestService> _logger = new();
    private readonly List<ConsumerMessage<DataImportEvent>> _queued = [];

    public DataImportRequestServiceTests()
    {
        _models.Setup(m => m.GetAsync(BatchTestSupport.Tenant, "Product"))
            .ReturnsAsync(new EntityModel(Schema(schemaName: "Product", collectionName: "Products", fields: [Field("ItemId"), Field("Name")]), null));
        _files.Setup(f => f.CheckAsync(FileId)).ReturnsAsync(46);
        _messages.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<DataImportEvent>>()))
            .Callback((ConsumerMessage<DataImportEvent> message) => _queued.Add(message))
            .Returns(Task.CompletedTask);
    }

    public void Dispose() => ClearContext();

    private DataImportRequestService Service() =>
        new(_models.Object, _files.Object, _transactions, _messages.Object, _logger);

    private static ImportDataRequest Body(string? schemaName = "Product", string? fileId = FileId, string? correlationId = "c-1") =>
        new() { SchemaName = schemaName, FileId = fileId, MessageCoRelationId = correlationId };

    /// <summary>The console's impersonated project session: the project's key and a token the authenticator accepts.</summary>
    private static HttpContext ConsoleSession()
    {
        var http = Request();
        SetContext(userId: "u1", tenantId: BatchTestSupport.Tenant, organizationId: "org-1", impersonated: true);
        return http;
    }

    private void NothingQueued()
    {
        _queued.Should().BeEmpty();
        _messages.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<DataImportEvent>>()), Times.Never);
    }

    private static void ShouldFail(ServiceResponse<ActionResponse> response, int status, string code)
    {
        response.HttpStatusCode.Should().Be(status);
        response.IsSuccess.Should().BeFalse();
        response.Message.Should().Be(code);
    }

    [Fact]
    public async Task Console_session_queues_one_event_with_the_checked_values_and_answers_200_H1()
    {
        var http = ConsoleSession();

        var response = await Service().QueueAsync(http, Body(), CancellationToken.None);

        response.HttpStatusCode.Should().Be(StatusCodes.Status200OK);
        response.IsSuccess.Should().BeTrue();
        response.Message.Should().BeNull();
        response.Errors.Should().BeEmpty();
        response.Data!.Acknowledged.Should().BeTrue();
        response.Data.ItemId.Should().Be(FileId);
        response.Data.TotalImpactedData.Should().Be(0);
        response.Data.Message.Should().BeNull();

        var message = _queued.Should().ContainSingle().Subject;
        message.ConsumerName.Should().Be(GraphQlConstant.DataGatewayQueueName);
        message.Payload.Should().BeEquivalentTo(new
        {
            FileId,
            ProjectKey = BatchTestSupport.Tenant,
            SchemaName = "Product",
            MessageCoRelationId = "c-1",
            CallerUserId = "u1",
            CallerTenantId = BatchTestSupport.Tenant,
            CallerOrganizationId = "org-1",
        });
        message.Payload.CreatedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
        _transactions.SupportChecks.Should().Be(1);
        _transactions.PinnedRuns.Should().Be(1);
    }

    [Fact]
    public async Task Endpoint_reads_only_the_file_record_never_its_content_H2()
    {
        await Service().QueueAsync(ConsoleSession(), Body(), CancellationToken.None);

        _files.Verify(f => f.CheckAsync(FileId), Times.Once);
        _files.Verify(f => f.ReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task No_blocks_key_is_401_and_nothing_else_is_checked_C4()
    {
        var http = Request(blocksKey: false);

        var response = await Service().QueueAsync(http, Body(), CancellationToken.None);

        ShouldFail(response, StatusCodes.Status401Unauthorized, "AUTH_NOT_AUTHENTICATED");
        response.Errors.Should().BeEmpty();
        _models.VerifyNoOtherCalls();
        _files.VerifyNoOtherCalls();
        NothingQueued();
    }

    [Fact]
    public async Task No_token_is_401_C4()
    {
        var http = Request(user: null);

        var response = await Service().QueueAsync(http, Body(), CancellationToken.None);

        ShouldFail(response, StatusCodes.Status401Unauthorized, "AUTH_NOT_AUTHENTICATED");
        _files.VerifyNoOtherCalls();
        NothingQueued();
    }

    [Fact]
    public async Task A_project_users_own_token_is_403_IMPORT_NOT_ALLOWED_D25()
    {
        var http = Request();
        SetContext(userId: "u1", tenantId: BatchTestSupport.Tenant, impersonated: false);

        var response = await Service().QueueAsync(http, Body(), CancellationToken.None);

        ShouldFail(response, StatusCodes.Status403Forbidden, "IMPORT_NOT_ALLOWED");
        response.Errors.Should().BeEmpty();
        _models.VerifyNoOtherCalls();
        _files.VerifyNoOtherCalls();
        _transactions.SupportChecks.Should().Be(0);
        NothingQueued();
    }

    [Fact]
    public async Task A_client_credentials_token_is_403_IMPORT_NOT_ALLOWED_D25()
    {
        var http = Request(user: "client-app");
        SetContext(userId: string.Empty, userName: string.Empty, tenantId: BatchTestSupport.Tenant, roles: ["app"], impersonated: false);

        var response = await Service().QueueAsync(http, Body(), CancellationToken.None);

        ShouldFail(response, StatusCodes.Status403Forbidden, "IMPORT_NOT_ALLOWED");
        NothingQueued();
    }

    [Fact]
    public async Task The_caller_is_checked_before_the_body()
    {
        var http = Request();
        SetContext(userId: "u1", tenantId: BatchTestSupport.Tenant, impersonated: false);

        var response = await Service().QueueAsync(http, null, CancellationToken.None);

        ShouldFail(response, StatusCodes.Status403Forbidden, "IMPORT_NOT_ALLOWED");
    }

    [Fact]
    public async Task An_empty_body_is_400_with_one_error_per_field_C9()
    {
        var response = await Service().QueueAsync(ConsoleSession(), null, CancellationToken.None);

        ShouldFail(response, StatusCodes.Status400BadRequest, "INVALID_REQUEST");
        response.Errors.Select(e => e.PropertyName).Should().Equal("SchemaName", "FileId", "MessageCoRelationId");
        _models.VerifyNoOtherCalls();
        NothingQueued();
    }

    [Theory]
    [InlineData(null, FileId, "c-1", "SchemaName")]
    [InlineData("", FileId, "c-1", "SchemaName")]
    [InlineData("1-not a name", FileId, "c-1", "SchemaName")]
    [InlineData("Product", "   ", "c-1", "FileId")]
    [InlineData("Product", FileId, null, "MessageCoRelationId")]
    [InlineData("Product", FileId, "", "MessageCoRelationId")]
    public async Task A_broken_field_is_400_naming_only_that_field_C9(string? schemaName, string? fileId, string? correlationId, string field)
    {
        var response = await Service().QueueAsync(ConsoleSession(), Body(schemaName, fileId, correlationId), CancellationToken.None);

        ShouldFail(response, StatusCodes.Status400BadRequest, "INVALID_REQUEST");
        response.Errors.Should().ContainSingle().Which.PropertyName.Should().Be(field);
        NothingQueued();
    }

    [Fact]
    public async Task Ids_of_128_characters_pass_and_129_fail_C9()
    {
        var at = new string('a', 128);
        _files.Setup(f => f.CheckAsync(at)).ReturnsAsync(10);
        var ok = await Service().QueueAsync(ConsoleSession(), Body(fileId: at, correlationId: at), CancellationToken.None);
        ok.HttpStatusCode.Should().Be(StatusCodes.Status200OK);

        var over = new string('a', 129);
        var response = await Service().QueueAsync(ConsoleSession(), Body(fileId: over, correlationId: over), CancellationToken.None);
        ShouldFail(response, StatusCodes.Status400BadRequest, "INVALID_REQUEST");
        response.Errors.Select(e => e.PropertyName).Should().Equal("FileId", "MessageCoRelationId");
        _queued.Should().ContainSingle();
    }

    [Fact]
    public async Task A_schema_not_in_the_live_version_is_404_SCHEMA_NOT_LIVE_and_the_file_is_not_checked_C6()
    {
        var response = await Service().QueueAsync(ConsoleSession(), Body(schemaName: "Missing"), CancellationToken.None);

        ShouldFail(response, StatusCodes.Status404NotFound, "SCHEMA_NOT_LIVE");
        _files.VerifyNoOtherCalls();
        NothingQueued();
    }

    [Fact]
    public async Task A_key_of_another_project_is_refused_by_the_schema_gate_with_401()
    {
        var http = ConsoleSession();
        http.Request.Headers["x-blocks-key"] = "another-project";
        RequestContextAccessor.Current = new RequestContext { BlocksKey = "another-project", IsRequestFromBlocksCloud = false };

        var response = await Service().QueueAsync(http, Body(), CancellationToken.None);

        ShouldFail(response, StatusCodes.Status401Unauthorized, "AUTH_NOT_AUTHENTICATED");
        NothingQueued();
    }

    [Theory]
    [InlineData("FILE_NOT_FOUND", StatusCodes.Status404NotFound)]
    [InlineData("FILE_TOO_LARGE", StatusCodes.Status413PayloadTooLarge)]
    public async Task A_missing_or_too_large_file_answers_its_code_and_transactions_are_not_checked_C6_C7(string code, int status)
    {
        _files.Setup(f => f.CheckAsync(FileId)).ThrowsAsync(new SchemaImportFileException(code, status));

        var response = await Service().QueueAsync(ConsoleSession(), Body(), CancellationToken.None);

        ShouldFail(response, status, code);
        _transactions.SupportChecks.Should().Be(0);
        NothingQueued();
    }

    [Fact]
    public async Task No_transactions_is_501_ATOMIC_NOT_SUPPORTED_with_the_text_and_nothing_queued_C2()
    {
        _transactions.Support = AtomicBatchSupport.NotAvailable;

        var response = await Service().QueueAsync(ConsoleSession(), Body(), CancellationToken.None);

        response.HttpStatusCode.Should().Be(StatusCodes.Status501NotImplemented);
        response.Message.Should().Be("ATOMIC_NOT_SUPPORTED");
        response.Errors.Should().BeEmpty();
        response.Data!.Message.Should().Be(
            "Importing data needs a data source with transactions (a MongoDB replica set). This project's data source has none, so nothing was imported.");
        response.Data.Acknowledged.Should().BeFalse();
        NothingQueued();
    }

    [Fact]
    public async Task A_failed_send_is_500_IMPORT_NOT_QUEUED_and_the_exception_is_only_logged()
    {
        _messages.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<DataImportEvent>>()))
            .ThrowsAsync(new InvalidOperationException("broker down at amqp://secret-host"));

        var response = await Service().QueueAsync(ConsoleSession(), Body(), CancellationToken.None);

        ShouldFail(response, StatusCodes.Status500InternalServerError, "IMPORT_NOT_QUEUED");
        response.Errors.Should().BeEmpty();
        response.Data.Should().BeNull();
        _logger.Errors.Should().ContainSingle().Which.Exception.Should().BeOfType<InvalidOperationException>();
    }

    private static HttpContext WithBody(HttpContext http, string body)
    {
        http.Request.Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body));
        return http;
    }

    [Fact]
    public async Task The_body_is_read_from_the_request_with_names_ignoring_case()
    {
        var http = WithBody(ConsoleSession(), $$"""{"schemaName":"Product","FILEID":"{{FileId}}","messageCoRelationId":"c-9"}""");

        var response = await Service().QueueAsync(http, CancellationToken.None);

        response.HttpStatusCode.Should().Be(StatusCodes.Status200OK);
        _queued.Single().Payload.MessageCoRelationId.Should().Be("c-9");
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("[1,2]")]
    [InlineData("")]
    public async Task A_body_that_is_not_a_JSON_object_is_400_naming_every_field(string body)
    {
        var response = await Service().QueueAsync(WithBody(ConsoleSession(), body), CancellationToken.None);

        ShouldFail(response, StatusCodes.Status400BadRequest, "INVALID_REQUEST");
        response.Errors.Select(e => e.PropertyName).Should().Equal("SchemaName", "FileId", "MessageCoRelationId");
        NothingQueued();
    }

    [Fact]
    public async Task A_field_that_is_not_a_string_is_400_naming_that_field()
    {
        var response = await Service().QueueAsync(
            WithBody(ConsoleSession(), $$"""{"schemaName":5,"fileId":"{{FileId}}","messageCoRelationId":"c-1"}"""), CancellationToken.None);

        ShouldFail(response, StatusCodes.Status400BadRequest, "INVALID_REQUEST");
        response.Errors.Should().ContainSingle().Which.PropertyName.Should().Be("SchemaName");
    }

    [Fact]
    public async Task A_malformed_body_from_a_caller_who_may_not_import_is_403_not_400_D25()
    {
        var http = WithBody(Request(), "{not json");
        SetContext(userId: "u1", tenantId: BatchTestSupport.Tenant, impersonated: false);

        var response = await Service().QueueAsync(http, CancellationToken.None);

        ShouldFail(response, StatusCodes.Status403Forbidden, "IMPORT_NOT_ALLOWED");
    }

    [Fact]
    public async Task A_body_over_64_KB_is_400()
    {
        var big = $$"""{"schemaName":"Product","fileId":"{{FileId}}","messageCoRelationId":"{{new string('c', 70_000)}}"}""";

        var response = await Service().QueueAsync(WithBody(ConsoleSession(), big), CancellationToken.None);

        ShouldFail(response, StatusCodes.Status400BadRequest, "INVALID_REQUEST");
    }

    [Fact]
    public async Task A_member_without_change_records_is_refused_with_IMPORT_NOT_ALLOWED_SPEC36_C9()
    {
        var http = ConsoleSession();
        http.WithMemberAccess(MemberAccessTestSupport.Member(SchemaAccessGate.ReadRecordsOperation));

        var response = await Service().QueueAsync(http, Body(), CancellationToken.None);

        ShouldFail(response, StatusCodes.Status403Forbidden, DataImportCodes.ImportNotAllowed);
        _files.VerifyNoOtherCalls();
        NothingQueued();
    }

    [Fact]
    public async Task A_member_with_change_records_queues_the_import_SPEC36_H11()
    {
        var http = ConsoleSession();
        http.WithMemberAccess(MemberAccessTestSupport.Member(SchemaAccessGate.ChangeRecordsOperation));

        var response = await Service().QueueAsync(http, Body(), CancellationToken.None);

        response.HttpStatusCode.Should().Be(StatusCodes.Status200OK);
        _queued.Should().ContainSingle();
    }

}
