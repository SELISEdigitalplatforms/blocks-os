using Blocks.Genesis;
using Blocks.Notifications;
using Blocks.Genesis.Notifications;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Models.Import;
using DataGateway.DomainService.Notifications;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Validators;
using DomainService.Storage;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Storage.DomainService.Services;
using System.Net;
using System.Text.Json;
using Data.Worker.Consumers.Schemas;

namespace Workers.Tests.DataHost;

public class SchemaImportEventConsumerTests
{
    private const string DownloadUrl = "https://blob.example.com/schema.json";

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public List<SentRequest> Requests { get; } = [];

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new SentRequest(
                request.Method,
                request.RequestUri!.ToString(),
                request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken)));

            return _responder(request);
        }
    }

    private sealed record SentRequest(HttpMethod Method, string Uri, string? Body);

    private sealed class Harness
    {
        public Mock<ISchemaImportService> ImportService { get; } = new();
        public Mock<IFileManagementService> FileManagement { get; } = new();
        public List<NotificationRequest> Published { get; } = [];
        public StubHandler Handler { get; }
        public SchemaImportEventConsumer Consumer { get; }

        public Harness(
            Func<HttpRequestMessage, HttpResponseMessage>? responder = null,
            ISchemaImportService? importService = null)
        {
            Handler = new StubHandler(responder ?? (_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([1, 2, 3]),
            }));

            var factory = new Mock<IHttpClientFactory>();
            factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(Handler));

            var publisher = new Mock<INotificationPublisher>();
            publisher.Setup(p => p.Publish(It.IsAny<NotificationRequest>())).Callback<NotificationRequest>(Published.Add);

            FileManagement.Setup(f => f.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>()))
                          .ReturnsAsync(new FileResponse { Url = DownloadUrl, Name = "schema.json" });

            ImportService.Setup(s => s.ProcessImportAsync(It.IsAny<SchemaImportEvent>(), It.IsAny<byte[]>()))
                         .ReturnsAsync(4);
            // An event without Items takes the legacy path: ImportAsync runs the whole-file import and names what it wrote.
            ImportService.Setup(s => s.ImportAsync(It.IsAny<SchemaImportEvent>(), It.IsAny<byte[]>()))
                         .Returns(async (SchemaImportEvent e, byte[] bytes) =>
                         {
                             var count = await ImportService.Object.ProcessImportAsync(e, bytes);
                             var result = new SchemaImportResult();
                             result.Created.AddRange(Enumerable.Range(1, count).Select(i => $"Schema{i}"));
                             return result;
                         });

            Consumer = new SchemaImportEventConsumer(
                importService ?? ImportService.Object,
                new SchemaImportFileReader(FileManagement.Object, factory.Object, NullLogger<SchemaImportFileReader>.Instance),
                new BuiltInNotificationSender(publisher.Object),
                NullLogger<SchemaImportEventConsumer>.Instance);
        }
    }

    private static JsonElement Payload(NotificationRequest request) =>
        JsonDocument.Parse(JsonSerializer.Serialize(request.Payload)).RootElement.Clone();

    private static SchemaImportEvent Event() => new()
    {
        FileId = "file-1",
        ProjectKey = "proj-1",
        MessageCoRelationId = "corr-1",
        CallerUserId = "user-1",
        CallerTenantId = "tenant-1",
    };

    [Fact]
    public async Task Consume_DownloadsTheFileAndHandsTheBytesToTheImportService()
    {
        var h = new Harness();

        await h.Consumer.Consume(Event());

        h.Handler.Requests.Should().Contain(r => r.Uri == DownloadUrl);
        h.ImportService.Verify(s => s.ProcessImportAsync(
            It.IsAny<SchemaImportEvent>(),
            It.Is<byte[]>(b => b.Length == 3)), Times.Once);
    }

    [Fact]
    public async Task Consume_ReportsTheImportedCountOnSuccess()
    {
        var h = new Harness();

        await h.Consumer.Consume(Event());

        var payload = Payload(h.Published.Single());
        payload.GetProperty("IsSuccess").GetBoolean().Should().BeTrue();
        payload.GetProperty("ImportedSchemaCount").GetInt32().Should().Be(4);
        payload.GetProperty("title").GetString().Should().Be("Schema Import Completed");
    }

    [Fact]
    public async Task Consume_NotifiesFailureWhenStorageHasNoUrlForTheFile()
    {
        var h = new Harness();
        h.FileManagement.Setup(f => f.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>()))
                        .ReturnsAsync(new FileResponse { Url = "", Name = "schema.json" });

        await h.Consumer.Consume(Event());

        h.ImportService.Verify(s => s.ProcessImportAsync(It.IsAny<SchemaImportEvent>(), It.IsAny<byte[]>()), Times.Never);
        var payload = Payload(h.Published.Single());
        payload.GetProperty("IsSuccess").GetBoolean().Should().BeFalse();
        payload.GetProperty("ImportedSchemaCount").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task Consume_NotifiesFailureWhenTheFileIsMissingEntirely()
    {
        var h = new Harness();
        h.FileManagement.Setup(f => f.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>()))
                        .ReturnsAsync((FileResponse?)null);

        await h.Consumer.Consume(Event());

        var payload = Payload(h.Published.Single());
        payload.GetProperty("IsSuccess").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Consume_NotifiesFailureWhenTheImportServiceThrows()
    {
        var h = new Harness();
        h.ImportService.Setup(s => s.ProcessImportAsync(It.IsAny<SchemaImportEvent>(), It.IsAny<byte[]>()))
                       .ThrowsAsync(new InvalidOperationException("bad schema"));

        await h.Consumer.Consume(Event());

        var payload = Payload(h.Published.Single());
        payload.GetProperty("IsSuccess").GetBoolean().Should().BeFalse();
        // C8: no exception text reaches the user.
        payload.GetProperty("Errors").GetArrayLength().Should().Be(0);
        payload.GetRawText().Should().NotContain("bad schema");
        payload.GetProperty("description").GetString().Should().Be("Schema import failed");
    }

    [Fact]
    public async Task Consume_ValidationFailure_SendsTheValidationMessagesInOrder_AndTheCorrelationId()
    {
        // E5 / C6: the validator's messages, in its order, as Errors.
        var h = new Harness();
        h.ImportService.Setup(s => s.ProcessImportAsync(It.IsAny<SchemaImportEvent>(), It.IsAny<byte[]>()))
                       .ThrowsAsync(new SchemaImportValidationException([
                           "Document[0]: CollectionName 'sb_Orders' is already used by schema 'Order'.",
                           "Document[2]: CollectionName 'SB_tags' is used by more than one document in this import file.",
                       ]));

        await h.Consumer.Consume(Event());

        var payload = Payload(h.Published.Single());
        payload.GetProperty("IsSuccess").GetBoolean().Should().BeFalse();
        payload.GetProperty("FileId").GetString().Should().Be("file-1");
        payload.GetProperty("CorrelationId").GetString().Should().Be("corr-1");
        payload.GetProperty("ImportedSchemaCount").GetInt32().Should().Be(0);
        payload.GetProperty("Errors").EnumerateArray().Select(e => e.GetString()).Should().Equal(
            "Document[0]: CollectionName 'sb_Orders' is already used by schema 'Order'.",
            "Document[2]: CollectionName 'SB_tags' is used by more than one document in this import file.");
        payload.GetProperty("title").GetString().Should().Be("Schema Import Completed");
        payload.GetProperty("description").GetString().Should().Be("Schema import failed");
    }

    [Fact]
    public async Task Consume_Success_SendsEmptyErrorsAndTheCorrelationId()
    {
        // H6
        var h = new Harness();

        await h.Consumer.Consume(Event());

        var payload = Payload(h.Published.Single());
        payload.GetProperty("IsSuccess").GetBoolean().Should().BeTrue();
        payload.GetProperty("Errors").GetArrayLength().Should().Be(0);
        payload.GetProperty("CorrelationId").GetString().Should().Be("corr-1");
        payload.GetProperty("description").GetString().Should().Be("Schema import completed successfully.");
    }

    [Fact]
    public async Task Consume_DownloadFailure_SendsEmptyErrors()
    {
        // C8: download failure.
        var h = new Harness(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        await h.Consumer.Consume(Event());

        var payload = Payload(h.Published.Single());
        payload.GetProperty("IsSuccess").GetBoolean().Should().BeFalse();
        payload.GetProperty("Errors").GetArrayLength().Should().Be(0);
    }

    // ---- #97: the import's own file errors reach the user (C4, C5) ----

    private static Func<HttpRequestMessage, HttpResponseMessage> Serving(string json) =>
        _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };

    [Theory]
    [InlineData("""{"Format":"blocks.data.schema-export","SchemaVersion":2,"Options":["Schema"],"ContentHash":"0000","Schemas":[]}""", "The file was changed after it was exported. Export it again.")]
    [InlineData("""{"Format":"something-else","SchemaVersion":2,"Options":["Schema"],"Schemas":[]}""", "The file is not a Blocks schema export file.")]
    [InlineData("""{"Format":"blocks.data.schema-export","SchemaVersion":3,"Options":["Schema"],"Schemas":[]}""", "This file uses export version 3, which this Blocks version cannot read.")]
    [InlineData("""{"Format":"blocks.data.schema-export","SchemaVersion":2,"Options":["Schema","All"],"Schemas":[]}""", "The file's Options are not valid.")]
    public async Task Consume_AnUnreadableVersion2File_NotifiesFailureWithTheFileMessage_AndWritesNothing(string json, string message)
    {
        var repository = new Mock<DataGateway.DomainService.Repositories.IDbRepository>(MockBehavior.Strict);
        var scopes = new Mock<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>(MockBehavior.Strict);
        var importService = new SchemaImportService(Mock.Of<IMessageClient>(), repository.Object, NullLogger<SchemaImportService>.Instance,
            new SchemaImportValidator(repository.Object), scopes.Object);
        var h = new Harness(Serving(json), importService);

        await h.Consumer.Consume(Event());

        var payload = Payload(h.Published.Single());
        payload.GetProperty("IsSuccess").GetBoolean().Should().BeFalse();
        payload.GetProperty("Errors").EnumerateArray().Select(e => e.GetString()).Should().Equal(message);
        payload.GetProperty("description").GetString().Should().Be("Schema import failed");
        repository.VerifyNoOtherCalls();
        scopes.VerifyNoOtherCalls();
    }
}
