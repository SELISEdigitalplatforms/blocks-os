using System.Net;
using System.Text.Json;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Data;
using Blocks.Genesis.Notifications;
using Blocks.Notifications;
using Data.Worker.Consumers.Schemas;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Services;
using DomainService.Storage;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Storage.DomainService.Services;

namespace Workers.Tests.DataHost;

/// <summary>
/// #345: the schema data export job in the worker. Build (mocked service) → upload (the real uploader against a stubbed
/// storage service and HTTP handler) → audit → exactly one <c>schema-export</c> notification (§6.4, §6.5, H8–H11,
/// C5, C9–C11).
/// </summary>
public sealed class SchemaDataExportEventConsumerTests : IDisposable
{
    private const string UploadUrl = "https://blob.example.com/upload";
    private const string Project = "proj-1";

    private readonly string _temp = Path.Combine(Path.GetTempPath(), "sde-consumer-" + Guid.NewGuid().ToString("N"));

    public SchemaDataExportEventConsumerTests()
    {
        Directory.CreateDirectory(_temp);
        Infrastructure.BlocksTestContext.Set(tenantId: Project);
    }

    public void Dispose()
    {
        Infrastructure.BlocksTestContext.Clear();
        Directory.Delete(_temp, recursive: true);
    }

    private sealed record SentRequest(HttpMethod Method, string Uri, Dictionary<string, List<string>> Headers, long? ContentLength, string? Body);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<SentRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var headers = request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
                .ToDictionary(h => h.Key, h => h.Value.ToList());
            Requests.Add(new SentRequest(request.Method, request.RequestUri!.ToString(), headers, request.Content?.Headers.ContentLength,
                request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken)));
            return responder(request);
        }
    }

    private sealed class Harness
    {
        public Mock<ISchemaDataExportService> Exports { get; } = new();
        public Mock<IFileManagementService> Files { get; } = new();
        public List<NotificationRequest> Published { get; } = [];
        public StubHandler Handler { get; }
        public SchemaDataExportEventConsumer Consumer { get; }
        public string FilePath { get; }
        public GetPreSignedUrlForUploadRequest? UploadRequest { get; private set; }

        public Harness(string temp, Func<HttpRequestMessage, HttpResponseMessage>? responder = null)
        {
            Handler = new StubHandler(responder ?? (_ => new HttpResponseMessage(HttpStatusCode.Created)));
            var factory = new Mock<IHttpClientFactory>();
            factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(Handler));
            var publisher = new Mock<INotificationPublisher>();
            publisher.Setup(p => p.Publish(It.IsAny<NotificationRequest>())).Callback<NotificationRequest>(Published.Add);

            FilePath = Path.Combine(temp, "export.json.tmp");
            System.IO.File.WriteAllText(FilePath, "{\"count\":2}");
            Exports.Setup(s => s.BuildExportFileAsync(It.IsAny<SchemaDataExportEvent>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new SchemaDataExportFile(FilePath, "Order_data_20261210081500.json", new FileInfo(FilePath).Length, 2, ["phone"]));
            Files.Setup(f => f.GetPerSignedUrlForUploadAsync(It.IsAny<GetPreSignedUrlForUploadRequest>()))
                .Callback<GetPreSignedUrlForUploadRequest>(r => UploadRequest = r)
                .ReturnsAsync(new GetPreSignedUrlForUploadResponse { IsSuccess = true, UploadUrl = UploadUrl, FileId = "file-1" });
            Files.Setup(f => f.DeleteFileForDirectoryCascadeAsync(It.IsAny<DeleteFileRequest>())).ReturnsAsync(new BaseResponse { IsSuccess = true });

            Consumer = new SchemaDataExportEventConsumer(
                Exports.Object,
                new SchemaDataExportUploader(Files.Object, factory.Object, NullLogger<SchemaDataExportUploader>.Instance),
                new BuiltInNotificationSender(publisher.Object),
                NullLogger<SchemaDataExportEventConsumer>.Instance);
        }

        public void VerifyNoAudit() =>
            Exports.Verify(s => s.InsertExportRecordAsync(It.IsAny<SchemaDataExportEvent>(), It.IsAny<SchemaDataExportFile>()), Times.Never);

        public void VerifyDeleted(Times times) =>
            Files.Verify(f => f.DeleteFileForDirectoryCascadeAsync(It.Is<DeleteFileRequest>(d => d.FileId == "file-1" && d.Permanent)), times);
    }

    private static JsonElement Payload(NotificationRequest request) =>
        JsonDocument.Parse(JsonSerializer.Serialize(request.Payload)).RootElement.Clone();

    private static SchemaDataExportEvent Event() => new()
    {
        FileId = "file-1", ProjectKey = Project, SchemaName = "Order", MessageCoRelationId = "corr-1",
        CallerUserId = "user-1", CallerTenantId = "tenant-1", CallerOrganizationId = "org-1",
    };

    private static void ShouldBeTheOneFailedNotification(Harness h)
    {
        var notification = h.Published.Should().ContainSingle().Subject;
        notification.ResponseValue.Should().Be("False");
        var payload = Payload(notification);
        payload.GetProperty("IsSuccess").GetBoolean().Should().BeFalse();
        payload.GetProperty("Kind").GetString().Should().Be("schema-data-export");
        payload.GetProperty("description").GetString().Should().Be("Data export failed.");
    }

    [Fact]
    public async Task Success_Uploads_The_File_As_A_Stream_Audits_And_Notifies_Once_H8_H10_H11()
    {
        var h = new Harness(_temp);

        await h.Consumer.Consume(Event());

        // H8: stored under the export's file id and name, in the Data Gateway module, without a declared size.
        h.UploadRequest!.ItemId.Should().Be("file-1");
        h.UploadRequest.Name.Should().Be("Order_data_20261210081500.json");
        h.UploadRequest.ModuleName.Should().Be(ModuleName.DataGateway);
        h.UploadRequest.ParentDirectoryId.Should().BeEmpty();
        h.UploadRequest.Tags.Should().Be("[\"File\"]");
        h.UploadRequest.SizeInBytes.Should().BeNull();
        var meta = JsonSerializer.Deserialize<Dictionary<string, MetaValue>>(h.UploadRequest.MetaData!)!;
        meta["FileName"].Value.Should().Be("Order_data_20261210081500.json");
        meta["Report"].Value.Should().Be("Schema Data Export");

        var put = h.Handler.Requests.Should().ContainSingle().Subject;
        put.Method.Should().Be(HttpMethod.Put);
        put.Uri.Should().Be(UploadUrl);
        put.Body.Should().Be("{\"count\":2}");
        put.ContentLength.Should().Be(11);

        h.Exports.Verify(s => s.InsertExportRecordAsync(It.Is<SchemaDataExportEvent>(e => e.FileId == "file-1"), It.IsAny<SchemaDataExportFile>()), Times.Once);
        h.Files.Verify(f => f.CompleteUploadAsync(It.IsAny<CompleteUploadRequest>()), Times.Never);
        h.VerifyDeleted(Times.Never());
        // P5: the job's temp file is gone.
        System.IO.File.Exists(h.FilePath).Should().BeFalse();

        var notification = h.Published.Should().ContainSingle().Subject;
        notification.Name.Should().Be("schema-export");
        notification.TenantId.Should().Be("tenant-1");
        notification.OrganizationId.Should().Be("org-1");
        notification.NamedUserIds.Should().Equal("user-1");
        notification.ResponseKey.Should().Be("corr-1");
        notification.ResponseValue.Should().Be("True");
        var payload = Payload(notification);
        payload.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(["IsSuccess", "FileId", "Kind", "ProjectKey", "SchemaName", "title", "description"]);
        payload.GetProperty("IsSuccess").GetBoolean().Should().BeTrue();
        payload.GetProperty("FileId").GetString().Should().Be("file-1");
        payload.GetProperty("Kind").GetString().Should().Be("schema-data-export");
        payload.GetProperty("ProjectKey").GetString().Should().Be(Project);
        payload.GetProperty("SchemaName").GetString().Should().Be("Order");
        payload.GetProperty("title").GetString().Should().Be("Data Export Completed");
        payload.GetProperty("description").GetString().Should().Be("Data export completed successfully.");
    }

    [Fact]
    public async Task Required_Headers_Are_Sent_And_Only_A_Verified_Completion_Succeeds_H9()
    {
        var h = new Harness(_temp);
        h.Files.Setup(f => f.GetPerSignedUrlForUploadAsync(It.IsAny<GetPreSignedUrlForUploadRequest>()))
            .ReturnsAsync(new GetPreSignedUrlForUploadResponse
            {
                IsSuccess = true, UploadUrl = UploadUrl, FileId = "file-1", FileVersionId = "v1", UploadCompletionRequired = true,
                RequiredHeaders = new() { ["x-ms-blob-type"] = "BlockBlob", ["Content-Type"] = "application/json" },
            });
        h.Files.Setup(f => f.CompleteUploadAsync(It.IsAny<CompleteUploadRequest>()))
            .ReturnsAsync(new CompleteUploadResponse { VerificationStatus = FileVerificationStatus.Verified });

        await h.Consumer.Consume(Event());

        var put = h.Handler.Requests.Single();
        put.Headers["x-ms-blob-type"].Should().Equal("BlockBlob");
        put.Headers["Content-Type"].Should().Equal("application/json");
        h.Files.Verify(f => f.CompleteUploadAsync(It.Is<CompleteUploadRequest>(c => c.FileId == "file-1" && c.FileVersionId == "v1")), Times.Once);
        Payload(h.Published.Single()).GetProperty("IsSuccess").GetBoolean().Should().BeTrue();
    }

    [Theory]
    [InlineData(FileVerificationStatus.Rejected)]
    [InlineData(FileVerificationStatus.Unverified)]
    public async Task Completion_Not_Verified_Deletes_The_Issued_File_And_Fails_C10(FileVerificationStatus status)
    {
        var h = new Harness(_temp);
        h.Files.Setup(f => f.GetPerSignedUrlForUploadAsync(It.IsAny<GetPreSignedUrlForUploadRequest>()))
            .ReturnsAsync(new GetPreSignedUrlForUploadResponse { IsSuccess = true, UploadUrl = UploadUrl, FileId = "file-1", UploadCompletionRequired = true });
        h.Files.Setup(f => f.CompleteUploadAsync(It.IsAny<CompleteUploadRequest>())).ReturnsAsync(new CompleteUploadResponse { VerificationStatus = status });

        await h.Consumer.Consume(Event());

        h.VerifyDeleted(Times.Once());
        h.VerifyNoAudit();
        System.IO.File.Exists(h.FilePath).Should().BeFalse();
        ShouldBeTheOneFailedNotification(h);
    }

    [Fact]
    public async Task Put_Failure_Deletes_The_Issued_File_Writes_No_Audit_And_Fails_C10()
    {
        var h = new Harness(_temp, _ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        await h.Consumer.Consume(Event());

        h.VerifyDeleted(Times.Once());
        h.VerifyNoAudit();
        System.IO.File.Exists(h.FilePath).Should().BeFalse();
        ShouldBeTheOneFailedNotification(h);
    }

    [Fact]
    public async Task Put_Throwing_Deletes_The_Issued_File_Even_When_The_Delete_Throws_C10()
    {
        var h = new Harness(_temp, _ => throw new HttpRequestException("network"));
        h.Files.Setup(f => f.DeleteFileForDirectoryCascadeAsync(It.IsAny<DeleteFileRequest>())).ThrowsAsync(new InvalidOperationException("storage down"));

        await h.Consumer.Consume(Event());

        h.VerifyDeleted(Times.Once());
        h.VerifyNoAudit();
        ShouldBeTheOneFailedNotification(h);
    }

    [Fact]
    public async Task No_Upload_Url_Fails_Without_A_Put_Or_A_Delete_C10()
    {
        var h = new Harness(_temp);
        h.Files.Setup(f => f.GetPerSignedUrlForUploadAsync(It.IsAny<GetPreSignedUrlForUploadRequest>()))
            .ReturnsAsync(new GetPreSignedUrlForUploadResponse { IsSuccess = false, UploadUrl = "" });

        await h.Consumer.Consume(Event());

        h.Handler.Requests.Should().BeEmpty();
        h.VerifyDeleted(Times.Never());
        h.VerifyNoAudit();
        System.IO.File.Exists(h.FilePath).Should().BeFalse();
        ShouldBeTheOneFailedNotification(h);
    }

    [Fact]
    public async Task Upload_Url_Request_Throwing_Fails_Without_A_Delete_C10()
    {
        var h = new Harness(_temp);
        h.Files.Setup(f => f.GetPerSignedUrlForUploadAsync(It.IsAny<GetPreSignedUrlForUploadRequest>())).ThrowsAsync(new InvalidOperationException("x"));

        await h.Consumer.Consume(Event());

        h.VerifyDeleted(Times.Never());
        ShouldBeTheOneFailedNotification(h);
    }

    [Fact]
    public async Task Read_Failure_Or_Schema_No_Longer_Live_Uploads_Nothing_And_Fails_C9_C10()
    {
        var h = new Harness(_temp);
        h.Exports.Setup(s => s.BuildExportFileAsync(It.IsAny<SchemaDataExportEvent>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SchemaDataExportException("not live"));

        await h.Consumer.Consume(Event());

        h.Files.VerifyNoOtherCalls();
        h.Handler.Requests.Should().BeEmpty();
        h.VerifyNoAudit();
        ShouldBeTheOneFailedNotification(h);
    }

    [Fact]
    public async Task A_Message_Context_Of_Another_Project_Fails_Before_Reading_C5()
    {
        Infrastructure.BlocksTestContext.Set(tenantId: "another-project");
        var h = new Harness(_temp);

        await h.Consumer.Consume(Event());

        h.Exports.Verify(s => s.BuildExportFileAsync(It.IsAny<SchemaDataExportEvent>(), It.IsAny<CancellationToken>()), Times.Never);
        h.Files.VerifyNoOtherCalls();
        ShouldBeTheOneFailedNotification(h);
    }

    [Fact]
    public async Task Audit_Failure_After_Upload_Fails_Like_The_Schema_Export()
    {
        var h = new Harness(_temp);
        h.Exports.Setup(s => s.InsertExportRecordAsync(It.IsAny<SchemaDataExportEvent>(), It.IsAny<SchemaDataExportFile>()))
            .ThrowsAsync(new InvalidOperationException("audit"));

        await h.Consumer.Consume(Event());

        System.IO.File.Exists(h.FilePath).Should().BeFalse();
        ShouldBeTheOneFailedNotification(h);
    }

    [Fact]
    public void Put_Request_Puts_A_Required_Content_Header_On_The_Content()
    {
        using var content = new MemoryStream([1, 2, 3]);
        using var request = SchemaDataExportUploader.PutRequest(
            new GetPreSignedUrlForUploadResponse { UploadUrl = UploadUrl, RequiredHeaders = new() { ["Content-Type"] = "application/json", ["x-ms-blob-type"] = "BlockBlob" } },
            content, 3);

        request.Content!.Headers.ContentLength.Should().Be(3);
        request.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        request.Headers.GetValues("x-ms-blob-type").Should().Equal("BlockBlob");
    }

    [Fact]
    public async Task A_Cancelled_Upload_Deletes_The_Issued_File_Before_The_Cancellation_Ends_The_Job_C10()
    {
        var h = new Harness(_temp);
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(h.Handler));
        var uploader = new SchemaDataExportUploader(h.Files.Object, factory.Object, NullLogger<SchemaDataExportUploader>.Instance);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        using var file = new SchemaDataExportFile(h.FilePath, "Order_data_20261210081500.json", 11, 2, []);

        var upload = () => uploader.UploadAsync("file-1", file, cancelled.Token);

        await upload.Should().ThrowAsync<OperationCanceledException>();
        h.VerifyDeleted(Times.Once());
    }

    [Fact]
    public void The_Upload_Client_Has_A_Long_Timeout_For_Files_Without_A_Record_Cap()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        services.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        services.AddHeavySchemaConsumers();
        using var provider = services.BuildServiceProvider();

        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(SchemaDataExportUploader.HttpClientName);

        client.Timeout.Should().Be(TimeSpan.FromMinutes(30));
    }
}
