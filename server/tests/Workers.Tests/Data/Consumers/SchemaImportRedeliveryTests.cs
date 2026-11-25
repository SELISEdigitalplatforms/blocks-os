using System.Net;
using System.Text.Json;
using Blocks.Genesis;
using DataGateway.DomainService.Helpers;
using Blocks.Genesis.DataAccess.Rules;
using Blocks.Genesis.Entities.Data;
using Blocks.Genesis.Notifications;
using Blocks.Notifications;
using Data.Worker.Consumers.Schemas;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Models.Export;
using DataGateway.DomainService.Models.Import;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Notifications;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Validators;
using DomainService.Storage;
using FluentAssertions;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using Storage.DomainService.Services;
using Workers.Tests.DataHost.Infrastructure;

namespace Workers.Tests.DataHost;

/// <summary>
/// #97 C8: the same SchemaImportEvent consumed twice, through the real import service, index service and MongoDB,
/// ends in the same state and the second delivery does not fail on the indexes the first one created.
/// #99: the reviewed job (an event with Items, built as the apply API builds them from the analysis) through the same
/// real services: redelivery, crash-resume, stale and blocked rows, failed indexes, the notification and the audit row.
/// </summary>
[Collection("Mongo")]
public class SchemaImportRedeliveryTests
{
    private const string Project = "proj-1";
    private static readonly DateTime ExportedAt = new(2026, 11, 25, 10, 0, 0, DateTimeKind.Utc);
    private readonly IMongoDatabase _database;
    private readonly DbRepository _repository;
    private readonly SchemaImportService _importService;
    private readonly Mock<ISchemaChangeNotifier> _schemaChangeNotifier = new();
    private readonly List<IndexCall> _indexCalls = [];
    private readonly List<NotificationRequest> _published = [];
    private readonly SchemaImportEventConsumer _consumer;
    private byte[] _file;
    private Func<CreateSchemaIndexRequest, bool> _throwOnCreate = _ => false;

    private sealed class FileHandler(Func<byte[]> file) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(file()) });
    }

    private sealed record IndexCall(string Op, bool Notify, bool Changed);

    /// <summary>The real index service, recording each create/drop the import makes and whether it changed something.</summary>
    private sealed class RecordingIndexService(SchemaIndexService inner, List<IndexCall> calls, Func<CreateSchemaIndexRequest, bool> throwOnCreate) : ISchemaIndexService
    {
        public Task<ServiceResponse<ActionResponse>> CreateIndexAsync(CreateSchemaIndexRequest request) => inner.CreateIndexAsync(request);
        public Task<ServiceResponse<SchemaIndexListResponse>> GetIndexesAsync(string schemaDefinitionItemId) => inner.GetIndexesAsync(schemaDefinitionItemId);
        public Task<ServiceResponse<ActionResponse>> DeleteIndexAsync(string itemId) => inner.DeleteIndexAsync(itemId);

        public Task<ServiceResponse<SchemaIndexListResponse>> GetIndexesAsync(string schemaDefinitionItemId, string databaseName) =>
            inner.GetIndexesAsync(schemaDefinitionItemId, databaseName);

        public async Task<ServiceResponse<ActionResponse>> CreateIndexAsync(CreateSchemaIndexRequest request, string databaseName, bool notify)
        {
            if (throwOnCreate(request))
                throw new TimeoutException("index build timed out");
            var response = await inner.CreateIndexAsync(request, databaseName, notify);
            calls.Add(new IndexCall("create", notify, response.IsSuccess));
            return response;
        }

        public async Task<ServiceResponse<ActionResponse>> DeleteIndexAsync(string itemId, string databaseName, bool notify)
        {
            var response = await inner.DeleteIndexAsync(itemId, databaseName, notify);
            calls.Add(new IndexCall("drop", notify, response.IsSuccess));
            return response;
        }
    }

    public SchemaImportRedeliveryTests(MongoFixture fixture)
    {
        _database = fixture.CreateDatabase();
        var contextProvider = new Mock<IDbContextProvider>();
        contextProvider.Setup(p => p.GetDatabase(Project)).Returns(_database);
        _repository = new DbRepository(contextProvider.Object, Mock.Of<IBlocksSecret>());

        var services = new ServiceCollection();
        services.AddSingleton<IDbRepository>(_repository);
        services.AddSingleton<IValidator<CreateSchemaIndexRequest>, CreateSchemaIndexRequestValidator>();
        services.AddScoped<IRequestValidator, RequestValidator>();
        services.AddScoped<ISchemaChangeLogService>(_ => new SchemaChangeLogService(_repository, NullLogger<SchemaChangeLogService>.Instance, _schemaChangeNotifier.Object));
        services.AddScoped<SchemaIndexService>();
        services.AddScoped<ISchemaIndexService>(sp => new RecordingIndexService(sp.GetRequiredService<SchemaIndexService>(), _indexCalls, r => _throwOnCreate(r)));
        var importService = new SchemaImportService(Mock.Of<IMessageClient>(), _repository, NullLogger<SchemaImportService>.Instance,
            new SchemaImportValidator(_repository), services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>());
        _importService = importService;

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
        _file = file;
        var http = new Mock<IHttpClientFactory>();
        http.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new FileHandler(() => _file)));
        var storage = new Mock<IFileManagementService>();
        storage.Setup(f => f.GetUrlForDownloadFileAsync(It.IsAny<GetFileRequest>())).ReturnsAsync(new FileResponse { Url = "https://blob.example.com/f", Name = "f.json" });
        var publisher = new Mock<INotificationPublisher>();
        publisher.Setup(p => p.Publish(It.IsAny<NotificationRequest>())).Callback<NotificationRequest>(_published.Add);

        _consumer = new SchemaImportEventConsumer(importService,
            new SchemaImportFileReader(storage.Object, http.Object, NullLogger<SchemaImportFileReader>.Instance),
            new BuiltInNotificationSender(publisher.Object), NullLogger<SchemaImportEventConsumer>.Instance);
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

    // ---- #99: the reviewed job ----

    private static ExportAccessPolicy Rls(string name, PolicyOperation operation = PolicyOperation.READ, PolicyRuleGroup? ruleGroup = null) =>
        new() { PolicyName = name, PolicyType = PolicyType.RLS, Operation = operation, IsAllowPolicy = true, RuleGroup = ruleGroup ?? new() };

    private static ExportValidationRule Rule(ValidationType type, object? value = null) => new() { Type = type, Value = value, IsActive = true };

    private static ExportIndexDefinition Index(string name, bool unique, params string[] fields) =>
        new() { Name = name, IsUnique = unique, Fields = fields.Select(f => new ExportIndexField { FieldName = f, Direction = 1 }).ToList() };

    private static SchemaExportDocument Doc(
        string name,
        string? description = null,
        bool emailUnique = false,
        bool phoneUnique = false,
        List<ExportAccessPolicy>? policies = null,
        List<ExportValidationRule>? codeRules = null,
        List<ExportIndexDefinition>? indexes = null,
        string? customerType = null) => new()
    {
        SchemaName = name, CollectionName = name + "s", SchemaType = SchemaType.Entity, Description = description,
        Fields =
        [
            new ExportFieldDefinition { Name = "code", Type = "String", ValidationRules = codeRules },
            new ExportFieldDefinition { Name = "email", Type = "String", IsUniqueData = emailUnique },
            new ExportFieldDefinition { Name = "phone", Type = "String", IsUniqueData = phoneUnique },
            .. customerType is null ? Array.Empty<ExportFieldDefinition>() : [new ExportFieldDefinition { Name = "customer", Type = customerType }],
        ],
        RowLevelPolicies = policies ?? [],
        Indexes = indexes,
    };

    private static byte[] File(SchemaExportOption options, params SchemaExportDocument[] documents) =>
        SchemaExchangeCodec.Write([.. documents], options, ExportedAt);

    /// <summary>Puts the project in a state through the import without a review (no audit row, as before #99).</summary>
    private Task SeedAsync(SchemaExportOption options, params SchemaExportDocument[] documents) =>
        _importService.ProcessImportAsync(new SchemaImportEvent { FileId = "seed", ProjectKey = Project }, File(options, documents));

    /// <summary>
    /// The event the apply API queues for <paramref name="file"/> right now: the analysis of the file against the
    /// project, each selected row's current fingerprint, current part hashes and planned unique-index operations.
    /// </summary>
    private async Task<(SchemaImportEvent Event, SchemaImportAnalysis Analysis)> ReviewedEventAsync(byte[] file, string fileId = "file-9", params string[] selected)
    {
        var parsed = SchemaExchangeCodec.Read(file);
        SchemaImportAnalyzer.Prepare(parsed);
        var analysis = await new SchemaImportAnalyzer(_repository, new SchemaImportValidator(_repository))
            .AnalyzeAsync(parsed, Project, runDuplicateChecks: false);
        var rows = selected.Length == 0 ? analysis.Rows : analysis.Rows.Where(r => selected.Contains(r.SchemaName)).ToList();
        rows.Should().OnlyContain(r => !r.IsBlocked, "the apply API queues only rows that are not blocked");

        var importEvent = new SchemaImportEvent
        {
            FileId = fileId, ProjectKey = Project, MessageCoRelationId = "corr-9",
            CallerUserId = "user-1", CallerTenantId = "tenant-1", CallerOrganizationId = "org-1",
            ContentHash = parsed.ContentHash,
            Items = rows.Select(r => new SchemaImportEventItem
            {
                SchemaName = r.SchemaName,
                ExpectedFingerprint = r.CurrentFingerprint,
                ExpectedParts = new SchemaImportPartHashes
                {
                    Schema = r.Current.Schema, Policies = r.Current.Policies, Validations = r.Current.Validations, Indexes = r.Current.Indexes,
                },
                UniqueIndexOps = r.UniqueIndexOps.ToList(),
            }).ToList(),
        };
        return (importEvent, analysis);
    }

    private async Task<JsonElement> ConsumeAsync(SchemaImportEvent importEvent, byte[] file)
    {
        _file = file;
        await _consumer.Consume(importEvent);
        return JsonDocument.Parse(JsonSerializer.Serialize(_published[^1].Payload)).RootElement.Clone();
    }

    private static string[] Names(JsonElement payload, string property) =>
        payload.GetProperty(property).EnumerateArray().Select(e => e.GetString()!).ToArray();

    private static (string, string)[] Skipped(JsonElement payload) =>
        payload.GetProperty("Skipped").EnumerateArray()
            .Select(e => (e.GetProperty("SchemaName").GetString()!, e.GetProperty("Reason").GetString()!)).ToArray();

    private static (string, string, string)[] FailedIndexes(JsonElement payload) =>
        payload.GetProperty("FailedIndexes").EnumerateArray()
            .Select(e => (e.GetProperty("SchemaName").GetString()!, e.GetProperty("IndexName").GetString()!, e.GetProperty("Reason").GetString()!)).ToArray();

    private async Task<SchemaDefinition?> StoredAsync(string name) =>
        (await _repository.GetItemsAsync<SchemaDefinition, SchemaDefinition>(Builders<SchemaDefinition>.Filter.Eq(s => s.SchemaName, name), databaseName: Project))
            .SingleOrDefault();

    private async Task<List<string>> PolicyNamesAsync(string schemaName) =>
        (await _repository.GetItemsAsync<DataAccessPolicy, DataAccessPolicy>(Builders<DataAccessPolicy>.Filter.Eq(p => p.SchemaName, schemaName), databaseName: Project))
            .Select(p => p.PolicyName).Order(StringComparer.Ordinal).ToList();

    private async Task<List<string>> RuleTypesAsync(string schemaId, string fieldName) =>
        (await _repository.GetItemsAsync<DataValidation, DataValidation>(
                Builders<DataValidation>.Filter.And(Builders<DataValidation>.Filter.Eq(v => v.SchemaId, schemaId), Builders<DataValidation>.Filter.Eq(v => v.FieldName, fieldName)),
                databaseName: Project))
            .SelectMany(v => v.Validations ?? []).Select(r => r.Type.ToString()).ToList();

    private async Task<List<string>> IndexDefinitionsAsync(string schemaId) =>
        (await _repository.GetItemsAsync<SchemaIndexDefinition, SchemaIndexDefinition>(
                Builders<SchemaIndexDefinition>.Filter.Eq(i => i.SchemaDefinitionItemId, schemaId), databaseName: Project))
            .Select(i => $"{i.Name}:{i.IsUnique}").Order(StringComparer.Ordinal).ToList();

    private async Task<List<string>> MongoIndexesAsync(string collection) =>
        (await _repository.ListIndexNamesAsync(collection, Project)).Order(StringComparer.Ordinal).ToList();

    private async Task<int> ChangeLogCountAsync() =>
        (await _repository.GetItemsAsync<SchemaChangeLog, SchemaChangeLog>(Builders<SchemaChangeLog>.Filter.Empty, databaseName: Project)).Count;

    private Task<List<BsonDocument>> AuditRowsAsync() =>
        _database.GetCollection<BsonDocument>(AuditLogDocument.CollectionName).Find(FilterDefinition<BsonDocument>.Empty).ToListAsync();

    private async Task EditDescriptionAsync(string schemaName, string description)
    {
        var schema = (await StoredAsync(schemaName))!;
        schema.Description = description;
        await _repository.UpsertAsync(schema, Project);
    }

    private void IndexCallsSentNoNotification()
    {
        _indexCalls.Should().OnlyContain(c => !c.Notify, "the import's index calls use notify: false (C19)");
        _schemaChangeNotifier.Verify(n => n.NotifyChangedAsync(It.IsAny<SchemaDefinition>(), It.IsAny<SchemaChangeType>()), Times.Never);
    }

    [Theory]
    [InlineData(SchemaExportOption.All)]
    [InlineData(SchemaExportOption.AccessPolicies | SchemaExportOption.ValidationRules)]
    public async Task Job_SameEventTwice_SecondReportsUnchanged_WritesNothing_C9(SchemaExportOption options)
    {
        // With Indexes in the file the index comes from its list; without, from the IsUniqueData rule (D19 create).
        var withIndexes = options.HasFlag(SchemaExportOption.Indexes);
        var file = File(options, Doc("Order", "Orders of a shop", emailUnique: !withIndexes, policies: [Rls("Readers")],
            codeRules: [Rule(ValidationType.NotEmpty)], indexes: withIndexes ? [Index("ux_email", true, "email")] : null));
        var (importEvent, _) = await ReviewedEventAsync(file);

        var first = await ConsumeAsync(importEvent, file);
        var changeLogs = await ChangeLogCountAsync();
        var audits = (await AuditRowsAsync()).Count;
        var callsBefore = _indexCalls.Count;
        var second = await ConsumeAsync(importEvent, file);

        Names(first, "Created").Should().Equal("Order");
        second.GetProperty("IsSuccess").GetBoolean().Should().BeTrue();
        Names(second, "Created").Should().BeEmpty();
        Names(second, "Updated").Should().BeEmpty();
        Names(second, "Unchanged").Should().Equal("Order");
        Skipped(second).Should().BeEmpty();
        FailedIndexes(second).Should().BeEmpty();
        second.GetProperty("ImportedSchemaCount").GetInt32().Should().Be(0);
        (await ChangeLogCountAsync()).Should().Be(changeLogs);
        audits.Should().Be(1);
        (await AuditRowsAsync()).Should().HaveCount(1);
        _indexCalls.Skip(callsBefore).Should().NotContain(c => c.Changed);
        (await MongoIndexesAsync("Orders")).Should().Contain(withIndexes ? "ux_email" : "email_1");
        IndexCallsSentNoNotification();
    }

    [Fact]
    public async Task Job_CrashAfterSchemaWrite_RedeliveryFinishesPoliciesAndValidations_ReportsUpdated_C10()
    {
        const SchemaExportOption options = SchemaExportOption.AccessPolicies | SchemaExportOption.ValidationRules;
        await SeedAsync(options, Doc("Order", "old", policies: [Rls("Readers")], codeRules: [Rule(ValidationType.NotEmpty)]));
        var file = File(options, Doc("Order", "new", policies: [Rls("Auditors")], codeRules: [Rule(ValidationType.MaxLength, 10)]));
        var (importEvent, analysis) = await ReviewedEventAsync(file);

        // The first delivery wrote the schema part, then the worker died.
        await _repository.UpsertAsync(analysis.Rows.Single().Incoming, Project);
        (await StoredAsync("Order"))!.Description.Should().Be("new");
        (await PolicyNamesAsync("Order")).Should().Equal("Readers");

        var payload = await ConsumeAsync(importEvent, file);

        payload.GetProperty("IsSuccess").GetBoolean().Should().BeTrue();
        Names(payload, "Updated").Should().Equal("Order");
        Skipped(payload).Should().BeEmpty();
        var order = (await StoredAsync("Order"))!;
        order.Description.Should().Be("new");
        (await PolicyNamesAsync("Order")).Should().Equal("Auditors");
        (await RuleTypesAsync(order.ItemId, "code")).Should().Equal(nameof(ValidationType.MaxLength));
    }

    [Fact]
    public async Task Job_CrashAfterSchemaWriteBeforeUniqueIndexOps_RedeliveryAppliesThem_ThirdRunChangesNoIndex_C22()
    {
        // No Indexes in the file: the IsUniqueData rule plans email_1 (off→on) and the drop of phone_1 (on→off).
        await SeedAsync(SchemaExportOption.Schema, Doc("Customer", phoneUnique: true));
        var customerId = (await StoredAsync("Customer"))!.ItemId;
        (await IndexDefinitionsAsync(customerId)).Should().Equal("phone_1:True");
        var file = File(SchemaExportOption.Schema, Doc("Customer", emailUnique: true));
        var (importEvent, analysis) = await ReviewedEventAsync(file);
        importEvent.Items!.Single().UniqueIndexOps.Select(o => $"{o.Op}:{o.IndexName}").Should().BeEquivalentTo("create:email_1", "drop:phone_1");

        // The first delivery wrote the schema (flags already as in the file), then the worker died before the index calls.
        await _repository.UpsertAsync(analysis.Rows.Single().Incoming, Project);
        var seedCalls = _indexCalls.Count;

        var second = await ConsumeAsync(importEvent, file);

        second.GetProperty("IsSuccess").GetBoolean().Should().BeTrue();
        Names(second, "Updated").Should().Equal("Customer");
        FailedIndexes(second).Should().BeEmpty();
        (await IndexDefinitionsAsync(customerId)).Should().Equal("email_1:True");
        (await MongoIndexesAsync("Customers")).Should().Contain("email_1").And.NotContain("phone_1");
        _indexCalls.Skip(seedCalls).Where(c => c.Changed).Select(c => c.Op).Should().BeEquivalentTo("create", "drop");

        var changeLogs = await ChangeLogCountAsync();
        var callsBefore = _indexCalls.Count;
        var third = await ConsumeAsync(importEvent, file);

        Names(third, "Unchanged").Should().Equal("Customer");
        Names(third, "Updated").Should().BeEmpty();
        _indexCalls.Skip(callsBefore).Should().NotContain(c => c.Changed);
        (await IndexDefinitionsAsync(customerId)).Should().Equal("email_1:True");
        (await ChangeLogCountAsync()).Should().Be(changeLogs);
        IndexCallsSentNoNotification();
    }

    [Fact]
    public async Task Job_SchemaChangedBetweenApiCheckAndJob_IsSkippedChangedAfterPreview_OthersApplied_C8()
    {
        const SchemaExportOption options = SchemaExportOption.AccessPolicies;
        await SeedAsync(options, Doc("Order", "old"), Doc("Customer", "old"));
        var file = File(options, Doc("Order", "from file"), Doc("Customer", "from file"));
        var (importEvent, _) = await ReviewedEventAsync(file);

        await EditDescriptionAsync("Order", "edited after the review");
        var payload = await ConsumeAsync(importEvent, file);

        payload.GetProperty("IsSuccess").GetBoolean().Should().BeTrue();
        Skipped(payload).Should().Equal(("Order", SchemaImportResult.ChangedAfterPreview));
        Names(payload, "Updated").Should().Equal("Customer");
        (await StoredAsync("Order"))!.Description.Should().Be("edited after the review");
        (await StoredAsync("Customer"))!.Description.Should().Be("from file");
    }

    private static PolicyRuleGroup LookupInTeam() => new()
    {
        Rules =
        [
            new PolicyRule
            {
                LeftSource = ConditionSource.SCHEMA_FIELD, LeftOperand = "code", Operator = PolicyOperator.EXISTS_IN,
                Reference = new PolicyReference
                {
                    SchemaName = "Team", FieldName = "ItemId",
                    Filter = new PolicyRuleGroup
                    {
                        Rules = [new PolicyRule { LeftSource = ConditionSource.SCHEMA_FIELD, LeftOperand = "MemberUserIds", Operator = PolicyOperator.EQUAL, RightSource = ConditionSource.AUTH, RightOperand = "UserId" }],
                    },
                },
            },
        ],
    };

    [Fact]
    public async Task Job_RowNowInvalidByCrossSchemaCheck_IsSkippedBlockedInvalid_AndNothingWrittenForIt_C23()
    {
        var team = new SchemaDefinition
        {
            ItemId = "sch-team", SchemaName = "Team", CollectionName = "Teams", SchemaType = SchemaType.Entity,
            Fields = [new FieldDefinition { Name = "MemberUserIds", Type = "String", IsArray = true }],
        };
        await _database.GetCollection<SchemaDefinition>("SchemaDefinitions").InsertOneAsync(team);
        var file = File(SchemaExportOption.AccessPolicies, Doc("Order", policies: [Rls("TeamOnly", ruleGroup: LookupInTeam())]), Doc("Customer"));
        var (importEvent, _) = await ReviewedEventAsync(file);

        // The lookup target is gone by the time the job runs: the cross-schema check now fails for Order alone.
        await _database.GetCollection<SchemaDefinition>("SchemaDefinitions").DeleteOneAsync(s => s.ItemId == "sch-team");
        var payload = await ConsumeAsync(importEvent, file);

        payload.GetProperty("IsSuccess").GetBoolean().Should().BeTrue();
        Skipped(payload).Should().Equal(("Order", SchemaImportResult.BlockedReason(SchemaImportReasonCode.Invalid)));
        Names(payload, "Created").Should().Equal("Customer");
        (await StoredAsync("Order")).Should().BeNull();
        (await PolicyNamesAsync("Order")).Should().BeEmpty();
        (await StoredAsync("Customer")).Should().NotBeNull();
    }

    [Fact]
    public async Task Job_RowNowBlockedByCollectionConflict_IsSkippedWithItsReasonCode()
    {
        var file = File(SchemaExportOption.Schema, Doc("Order"), Doc("Customer"));
        var (importEvent, _) = await ReviewedEventAsync(file);

        // Another schema took the collection after the review.
        await _database.GetCollection<SchemaDefinition>("SchemaDefinitions").InsertOneAsync(new SchemaDefinition
        {
            ItemId = "sch-other", SchemaName = "Purchase", CollectionName = "Orders", SchemaType = SchemaType.Entity, Fields = [],
        });
        var payload = await ConsumeAsync(importEvent, file);

        Skipped(payload).Should().Equal(("Order", SchemaImportResult.BlockedReason(SchemaImportReasonCode.CollectionNameConflict)));
        Names(payload, "Created").Should().Equal("Customer");
        (await StoredAsync("Order")).Should().BeNull();
    }

    [Fact]
    public async Task Job_IndexCreateFails_IsReportedInFailedIndexes_AndTheRestCompletes_C11()
    {
        // Duplicate codes already in the collection: the unique index cannot be built.
        await _database.GetCollection<BsonDocument>("Orders").InsertManyAsync([new BsonDocument("code", "A"), new BsonDocument("code", "A")]);
        var file = File(SchemaExportOption.All,
            Doc("Order", indexes: [Index("ux_code", true, "code"), Index("ix_email", false, "email")]),
            Doc("Customer", indexes: []));
        var (importEvent, _) = await ReviewedEventAsync(file);

        var payload = await ConsumeAsync(importEvent, file);

        payload.GetProperty("IsSuccess").GetBoolean().Should().BeTrue();
        FailedIndexes(payload).Should().Equal(("Order", "ux_code", "UNIQUE_INDEX_CONFLICT"));
        Names(payload, "Created").Should().Equal("Order", "Customer");
        (await MongoIndexesAsync("Orders")).Should().Contain("ix_email").And.NotContain("ux_code");
        (await IndexDefinitionsAsync((await StoredAsync("Order"))!.ItemId)).Should().Equal("ix_email:False");
    }

    [Fact]
    public async Task Job_IndexCallThrows_IsReportedAsIndexCallFailed_AndTheRestCompletes_C11()
    {
        var file = File(SchemaExportOption.All,
            Doc("Order", indexes: [Index("ux_code", true, "code"), Index("ix_email", false, "email")]),
            Doc("Customer", indexes: []));
        var (importEvent, _) = await ReviewedEventAsync(file);
        // The index service throws (e.g. a lost connection) instead of returning one of its error codes.
        _throwOnCreate = r => r.Name == "ux_code";

        var payload = await ConsumeAsync(importEvent, file);

        payload.GetProperty("IsSuccess").GetBoolean().Should().BeTrue();
        payload.GetProperty("Errors").GetArrayLength().Should().Be(0);
        FailedIndexes(payload).Should().Equal(("Order", "ux_code", SchemaImportService.IndexCallFailed));
        payload.GetRawText().Should().NotContain("index build timed out");
        Names(payload, "Created").Should().Equal("Order", "Customer");
        (await MongoIndexesAsync("Orders")).Should().Contain("ix_email").And.NotContain("ux_code");
    }

    [Fact]
    public async Task Job_Notification_CarriesTheExistingFieldsAndWhatWasDone_H10()
    {
        await SeedAsync(SchemaExportOption.All, Doc("Customer", "old", indexes: []), Doc("Tag", "same", indexes: []), Doc("Payment", "old", indexes: []));
        await _database.GetCollection<BsonDocument>("Orders").InsertManyAsync([new BsonDocument("code", "A"), new BsonDocument("code", "A")]);
        var file = File(SchemaExportOption.All,
            Doc("Order", indexes: [Index("ux_code", true, "code")]),
            Doc("Customer", "new", indexes: []),
            Doc("Tag", "same", indexes: []),
            Doc("Payment", "new", indexes: []));
        var (importEvent, _) = await ReviewedEventAsync(file, "file-h10");
        await EditDescriptionAsync("Payment", "edited after the review");

        var payload = await ConsumeAsync(importEvent, file);

        payload.GetProperty("IsSuccess").GetBoolean().Should().BeTrue();
        payload.GetProperty("FileId").GetString().Should().Be("file-h10");
        payload.GetProperty("ImportedSchemaCount").GetInt32().Should().Be(2);
        payload.GetProperty("Errors").GetArrayLength().Should().Be(0);
        payload.GetProperty("CorrelationId").GetString().Should().Be("corr-9");
        payload.GetProperty("title").GetString().Should().Be("Schema Import Completed");
        payload.GetProperty("description").GetString().Should().Be("Schema import completed successfully.");
        Names(payload, "Created").Should().Equal("Order");
        Names(payload, "Updated").Should().Equal("Customer");
        Names(payload, "Unchanged").Should().Equal("Tag");
        Skipped(payload).Should().Equal(("Payment", "changedAfterPreview"));
        FailedIndexes(payload).Should().Equal(("Order", "ux_code", "UNIQUE_INDEX_CONFLICT"));
    }

    [Fact]
    public async Task Job_Audit_OneRowWhenSomethingWasWritten_NoneOtherwise_H11()
    {
        const SchemaExportOption options = SchemaExportOption.AccessPolicies;
        await SeedAsync(options, Doc("Order", "old", policies: [Rls("Readers")]));

        var same = File(options, Doc("Order", "old", policies: [Rls("Readers")]));
        var (noOp, _) = await ReviewedEventAsync(same, "file-same");
        var nothing = await ConsumeAsync(noOp, same);

        Names(nothing, "Unchanged").Should().Equal("Order");
        (await AuditRowsAsync()).Should().BeEmpty();

        var changed = File(options, Doc("Order", "new", policies: [Rls("Readers")]), Doc("Customer"));
        var (write, _) = await ReviewedEventAsync(changed, "file-changed");
        var written = await ConsumeAsync(write, changed);

        Names(written, "Updated").Should().Equal("Order");
        Names(written, "Created").Should().Equal("Customer");
        var audit = (await AuditRowsAsync()).Should().ContainSingle().Subject;
        audit["Action"].AsString.Should().Be("schema-import");
        audit["ResourceType"].AsString.Should().Be("SchemaImport");
        audit["ResourceId"].AsString.Should().Be("file-changed");
        audit["TenantId"].AsString.Should().Be(Project);
        var detail = JsonSerializer.Deserialize<Dictionary<string, string>>(audit["Detail"].AsString)!;
        detail.Should().Contain("Created", "1").And.Contain("Updated", "1").And.Contain("Skipped", "0");
    }

    [Fact]
    public async Task Job_ContentHashOfTheEventDiffersFromTheFile_FailsWithTheExportAgainMessage_WritesNothing()
    {
        var file = File(SchemaExportOption.Schema, Doc("Order"));
        var (importEvent, _) = await ReviewedEventAsync(file);
        importEvent.ContentHash = new string('0', 64);

        var payload = await ConsumeAsync(importEvent, file);

        payload.GetProperty("IsSuccess").GetBoolean().Should().BeFalse();
        Names(payload, "Errors").Should().Equal("The file was changed after it was exported. Export it again.");
        (await StoredAsync("Order")).Should().BeNull();
        (await AuditRowsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Job_IndexCreatesAndDrops_SendNoPerIndexSchemaChangedNotification_C19()
    {
        await SeedAsync(SchemaExportOption.All, Doc("Order", indexes: []));
        var orderId = (await StoredAsync("Order"))!.ItemId;
        var withOld = File(SchemaExportOption.All, Doc("Order", indexes: [Index("ix_old", false, "code")]));
        await ConsumeAsync((await ReviewedEventAsync(withOld)).Event, withOld);
        var withNew = File(SchemaExportOption.All, Doc("Order", indexes: [Index("ix_new", false, "email")]));

        var payload = await ConsumeAsync((await ReviewedEventAsync(withNew)).Event, withNew);

        Names(payload, "Updated").Should().Equal("Order");
        _indexCalls.Where(c => c.Changed).Select(c => c.Op).Should().Equal("create", "drop", "create");
        (await IndexDefinitionsAsync(orderId)).Should().Equal("ix_new:False");
        IndexCallsSentNoNotification();
    }

    [Fact]
    public async Task Job_OldEventJsonWithoutItems_TakesTheLegacyPath_ImportsEverySchema_C14()
    {
        var old = JsonSerializer.Deserialize<SchemaImportEvent>(System.IO.File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "messages", "SchemaImportEvent.json")))!;
        old.ProjectKey = Project;
        old.Items.Should().BeNull();

        var payload = await ConsumeAsync(old, _file);

        payload.GetProperty("IsSuccess").GetBoolean().Should().BeTrue();
        Names(payload, "Created").Should().Equal("Customer");
        Skipped(payload).Should().BeEmpty();
        (await StoredAsync("Customer")).Should().NotBeNull();
    }
}
