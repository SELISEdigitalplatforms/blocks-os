using System.Net;
using System.Text.Json;
using Blocks.Genesis;
using DataGateway.DomainService.Helpers;
using Blocks.Genesis.Entities.Data;
using Blocks.Genesis.Notifications;
using Blocks.Notifications;
using Data.Worker.Consumers.Schemas;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Models.Export;
using DataGateway.DomainService.Notifications;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Validators;
using DomainService.Storage;
using FluentAssertions;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;
using Moq;
using Storage.DomainService.Services;
using Workers.Tests.DataHost.Infrastructure;

namespace Workers.Tests.DataHost;

/// <summary>
/// #97 C8: the same SchemaImportEvent consumed twice, through the real import service, index service and MongoDB,
/// ends in the same state and the second delivery does not fail on the indexes the first one created.
/// </summary>
[Collection("Mongo")]
public class SchemaImportRedeliveryTests
{
    private const string Project = "proj-1";
    private readonly DbRepository _repository;
    private readonly List<NotificationRequest> _published = [];
    private readonly SchemaImportEventConsumer _consumer;

    private sealed class FileHandler(byte[] file) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(file) });
    }

    public SchemaImportRedeliveryTests(MongoFixture fixture)
    {
        var database = fixture.CreateDatabase();
        var contextProvider = new Mock<IDbContextProvider>();
        contextProvider.Setup(p => p.GetDatabase(Project)).Returns(database);
        _repository = new DbRepository(contextProvider.Object, Mock.Of<IBlocksSecret>());

        var services = new ServiceCollection();
        services.AddSingleton<IDbRepository>(_repository);
        services.AddSingleton<IValidator<CreateSchemaIndexRequest>, CreateSchemaIndexRequestValidator>();
        services.AddScoped<IRequestValidator, RequestValidator>();
        services.AddScoped<ISchemaChangeLogService>(_ => new SchemaChangeLogService(_repository, NullLogger<SchemaChangeLogService>.Instance, Mock.Of<ISchemaChangeNotifier>()));
        services.AddScoped<ISchemaIndexService, SchemaIndexService>();
        var importService = new SchemaImportService(Mock.Of<IMessageClient>(), _repository, NullLogger<SchemaImportService>.Instance,
            new SchemaImportValidator(_repository), services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>());

        var file = JsonSerializer.SerializeToUtf8Bytes(new List<SchemaExportDocument>
        {
            new()
            {
                SchemaName = "Customer", CollectionName = "Customers", SchemaType = SchemaType.Entity,
                Fields =
                [
                    new ExportFieldDefinition { Name = "email", Type = "String", IsUniqueData = true },
                    new ExportFieldDefinition { Name = "location", Type = GeoJsonValidator.TypeName },
                ],
                RowLevelPolicies = [new ExportAccessPolicy { PolicyName = "Readers", PolicyType = PolicyType.RLS, Operation = PolicyOperation.READ, IsAllowPolicy = true }],
            },
        });
        var http = new Mock<IHttpClientFactory>();
        http.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new FileHandler(file)));
        var storage = new Mock<IFileManagementService>();
        storage.Setup(f => f.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>())).ReturnsAsync(new FileResponse { Url = "https://blob.example.com/f", Name = "f.json" });
        var publisher = new Mock<INotificationPublisher>();
        publisher.Setup(p => p.Publish(It.IsAny<NotificationRequest>())).Callback<NotificationRequest>(_published.Add);

        _consumer = new SchemaImportEventConsumer(importService, storage.Object, new BuiltInNotificationSender(publisher.Object), http.Object,
            NullLogger<SchemaImportEventConsumer>.Instance);
    }

    private async Task<string> StateAsync()
    {
        var schemas = await _repository.GetItemsAsync<SchemaDefinition, SchemaDefinition>(Builders<SchemaDefinition>.Filter.Empty, databaseName: Project);
        var policies = await _repository.GetItemsAsync<DataAccessPolicy, DataAccessPolicy>(Builders<DataAccessPolicy>.Filter.Empty, databaseName: Project);
        var indexes = await _repository.GetItemsAsync<SchemaIndexDefinition, SchemaIndexDefinition>(Builders<SchemaIndexDefinition>.Filter.Empty, databaseName: Project);
        var mongoIndexes = await _repository.ListIndexNamesAsync("Customers", Project);
        var indexLogs = (await _repository.GetItemsAsync<SchemaChangeLog, SchemaChangeLog>(Builders<SchemaChangeLog>.Filter.Empty, databaseName: Project))
            .Count(l => l.ChangeType is SchemaChangeType.SchemaIndexCreate or SchemaChangeType.SchemaIndexDelete);
        return string.Join(" | ",
            string.Join(",", schemas.Select(s => $"{s.ItemId}:{s.SchemaName}:{string.Join("/", s.Fields.Select(f => $"{f.Name}={f.IsUniqueData}"))}")),
            string.Join(",", policies.Select(p => $"{p.SchemaId}:{p.PolicyName}")),
            string.Join(",", indexes.Select(i => $"{i.SchemaDefinitionItemId}:{i.Name}:{i.IsUnique}")),
            string.Join(",", mongoIndexes.Order(StringComparer.Ordinal)),
            indexLogs);
    }

    [Fact]
    public async Task TheSameEventConsumedTwice_EndsInTheSameState_AndBothSucceed()
    {
        var importEvent = new SchemaImportEvent { FileId = "file-1", ProjectKey = Project, CallerUserId = "user-1", CallerTenantId = "tenant-1" };

        await _consumer.Consume(importEvent);
        var afterFirst = await StateAsync();
        await _consumer.Consume(importEvent);

        (await StateAsync()).Should().Be(afterFirst);
        afterFirst.Should().Contain("Customer:email=True").And.Contain(":Readers").And.Contain(":email_1:True")
            .And.Contain("_id_,email_1,location_2dsphere").And.EndWith("| 1");
        _published.Should().HaveCount(2);
        _published.Select(p => JsonDocument.Parse(JsonSerializer.Serialize(p.Payload)).RootElement.GetProperty("IsSuccess").GetBoolean())
            .Should().Equal(true, true);
    }
}
