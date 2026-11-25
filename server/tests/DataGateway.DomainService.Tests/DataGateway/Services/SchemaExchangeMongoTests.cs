using System.Reflection;
using System.Text.Json.Nodes;
using Blocks.Genesis;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Models.Export;
using DataGateway.DomainService.Notifications;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Tests.Infrastructure;
using DataGateway.DomainService.Validators;
using FluentAssertions;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;
using Moq;

namespace DataGateway.DomainService.Tests.Services;

/// <summary>
/// Schema export and import (#97) against a real MongoDB, with the real index and change-log services in the
/// import's own DI scope: the round trip, the IsUniqueData index rules, redelivery and the tenant database.
/// </summary>
[Collection("Mongo")]
public class SchemaExchangeMongoTests
{
    private const string Source = "source";
    private const string Tenant = "tenant";
    private readonly IMongoDatabase _ambient;
    private readonly DbRepository _repository;
    private readonly Mock<ISchemaChangeNotifier> _notifier = new();
    private readonly IServiceScopeFactory _scopes;

    public SchemaExchangeMongoTests(MongoFixture fixture)
    {
        var source = fixture.CreateDatabase();
        var tenant = fixture.CreateDatabase();
        _ambient = fixture.CreateDatabase();
        var contextProvider = new Mock<IDbContextProvider>();
        contextProvider.Setup(p => p.GetDatabase(Source)).Returns(source);
        contextProvider.Setup(p => p.GetDatabase(Tenant)).Returns(tenant);
        // The ambient (request) database is another one: anything the import wrote there would be a C10 failure.
        contextProvider.Setup(p => p.GetDatabase()).Returns(_ambient);
        _repository = new DbRepository(contextProvider.Object, Mock.Of<IBlocksSecret>());

        var services = new ServiceCollection();
        services.AddSingleton<IDbRepository>(_repository);
        services.AddSingleton<IValidator<CreateSchemaIndexRequest>, CreateSchemaIndexRequestValidator>();
        services.AddScoped<IRequestValidator, RequestValidator>();
        services.AddScoped<ISchemaChangeLogService>(_ => new SchemaChangeLogService(_repository, NullLogger<SchemaChangeLogService>.Instance, _notifier.Object));
        services.AddScoped<ISchemaIndexService, SchemaIndexService>();
        _scopes = services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
    }

    private SchemaImportService Importer(IDbRepository? repository = null) =>
        new(Mock.Of<IMessageClient>(), repository ?? _repository, NullLogger<SchemaImportService>.Instance, new SchemaImportValidator(_repository), _scopes);

    private Task<int> ImportAsync(byte[] file, IDbRepository? repository = null) =>
        Importer(repository).ProcessImportAsync(new SchemaImportEvent { FileId = "f", ProjectKey = Tenant }, file);

    private async Task<JsonObject> ExportAsync(string project, SchemaExportOption option)
    {
        var (bytes, _) = await new SchemaExportService(Mock.Of<IMessageClient>(), _repository, NullLogger<SchemaExportService>.Instance)
            .BuildExportBytesAsync(new SchemaExportEvent { FileId = "f", ProjectKey = project, ExportOption = option });
        return JsonNode.Parse(bytes)!.AsObject();
    }

    private static byte[] Bytes(JsonNode node) => System.Text.Encoding.UTF8.GetBytes(node.ToJsonString());

    private static SchemaExportDocument CustomerDocument(bool emailUnique, bool codeUnique = false) => new()
    {
        SchemaName = "Customer", CollectionName = "Customers", SchemaType = SchemaType.Entity,
        Fields =
        [
            new ExportFieldDefinition { Name = "email", Type = "String", IsUniqueData = emailUnique },
            new ExportFieldDefinition { Name = "name", Type = "String" },
            new ExportFieldDefinition { Name = "code", Type = "String", IsUniqueData = codeUnique },
            new ExportFieldDefinition { Name = "location", Type = GeoJsonValidator.TypeName },
        ],
    };

    private async Task<SchemaDefinition> StoredCustomerAsync() =>
        (await _repository.GetItemsAsync<SchemaDefinition, SchemaDefinition>(
            Builders<SchemaDefinition>.Filter.Eq(s => s.SchemaName, "Customer"), databaseName: Tenant)).Single();

    private async Task<List<SchemaChangeType>> IndexChangeLogsAsync() =>
        (await _repository.GetItemsAsync<SchemaChangeLog, SchemaChangeLog>(Builders<SchemaChangeLog>.Filter.Empty, databaseName: Tenant))
            .Select(l => l.ChangeType)
            .Where(t => t is SchemaChangeType.SchemaIndexCreate or SchemaChangeType.SchemaIndexDelete)
            .ToList();

    private async Task<List<string>> IndexRowsAsync() =>
        (await _repository.GetItemsAsync<SchemaIndexDefinition, SchemaIndexDefinition>(Builders<SchemaIndexDefinition>.Filter.Empty, databaseName: Tenant))
            .Select(i => i.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();

    private async Task<List<string>> MongoIndexesAsync() =>
        (await _repository.ListIndexNamesAsync("Customers", Tenant)).OrderBy(n => n, StringComparer.Ordinal).ToList();

    private async Task SeedSourceAsync()
    {
        var customer = new SchemaDefinition
        {
            ItemId = "src-customer", SchemaName = "Customer", CollectionName = "Customers", SchemaType = SchemaType.Entity,
            ReadAccessLevel = SchemaAccessLevel.Custom,
            Fields =
            [
                new FieldDefinition { Name = "email", Type = "String", IsUniqueData = true, RequiredOn = RequiredOn.Both },
                new FieldDefinition { Name = "name", Type = "String", RequiredOn = RequiredOn.Insert },
                new FieldDefinition { Name = "nick", Type = "String", RequiredOn = RequiredOn.Update },
                new FieldDefinition { Name = "location", Type = GeoJsonValidator.TypeName },
            ],
        };
        customer.AddDefaultFields();
        var address = new SchemaDefinition
        {
            ItemId = "src-address", SchemaName = "Address", SchemaType = SchemaType.Dto,
            Fields = [new FieldDefinition { Name = "street", Type = "String", RequiredOn = RequiredOn.Both }],
        };
        await _repository.InsertManyAsync(new List<SchemaDefinition> { customer, address }, Source);
        await _repository.InsertManyAsync(new List<DataAccessPolicy>
        {
            new() { ItemId = "pol-rls", SchemaId = "src-customer", SchemaName = "Customer", PolicyName = "Readers", PolicyType = PolicyType.RLS, Operation = PolicyOperation.READ, IsAllowPolicy = true },
            new() { ItemId = "pol-cls", SchemaId = "src-customer", SchemaName = "Customer", PolicyName = "Hide name", PolicyType = PolicyType.CLS, Operation = PolicyOperation.READ, FieldNames = ["name"] },
        }, Source);
        await _repository.InsertManyAsync(new List<DataValidation>
        {
            new() { ItemId = "val-email", SchemaId = "src-customer", FieldName = "email", Validations = [new ValidationRule { Type = ValidationType.NotEmpty, IsActive = true, ErrorMessage = "Email is required" }] },
        }, Source);
    }

    [Fact]
    public async Task RoundTrip_IntoAnEmptyProject_GivesEqualSchemasPoliciesValidationsAndRequiredOn()
    {
        // H13
        await SeedSourceAsync();
        const SchemaExportOption option = SchemaExportOption.AccessPolicies | SchemaExportOption.ValidationRules;
        var exported = await ExportAsync(Source, option);

        (await ImportAsync(Bytes(exported))).Should().Be(2);

        var reExported = await ExportAsync(Tenant, option);
        reExported["Schemas"]!.ToJsonString().Should().Be(exported["Schemas"]!.ToJsonString());
        reExported["ContentHash"]!.GetValue<string>().Should().Be(exported["ContentHash"]!.GetValue<string>());
        (await StoredCustomerAsync()).Fields.Where(f => f.Name is "email" or "name" or "nick" or "location")
            .Select(f => (f.Name, f.RequiredOn))
            .Should().Equal(("email", RequiredOn.Both), ("name", RequiredOn.Insert), ("nick", RequiredOn.Update), ("location", RequiredOn.None));
    }

    [Fact]
    public async Task LegacyFile_WithANewUniqueField_CreatesItsIndex_AndARedeliveryChangesNothing()
    {
        // Example 4, H10, H11, H12, C8, C10
        var file = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new List<SchemaExportDocument> { CustomerDocument(emailUnique: true) });

        (await ImportAsync(file)).Should().Be(1);
        var itemId = (await StoredCustomerAsync()).ItemId;
        (await ImportAsync(file)).Should().Be(1);

        (await StoredCustomerAsync()).ItemId.Should().Be(itemId);
        (await IndexRowsAsync()).Should().Equal("email_1");
        (await MongoIndexesAsync()).Should().Equal("_id_", "email_1", "location_2dsphere");
        (await IndexChangeLogsAsync()).Should().Equal(SchemaChangeType.SchemaIndexCreate);
        _notifier.Verify(n => n.NotifyChangedAsync(It.IsAny<SchemaDefinition>(), It.IsAny<SchemaChangeType>()), Times.Never);
        (await (await _ambient.ListCollectionNamesAsync()).ToListAsync()).Should().BeEmpty("every read and write uses the event's ProjectKey");
    }

    private async Task GivenTargetWithThreeIndexesAsync()
    {
        await ImportAsync(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new List<SchemaExportDocument> { CustomerDocument(emailUnique: true, codeUnique: true) }));
        await using var scope = _scopes.CreateAsyncScope();
        var indexes = scope.ServiceProvider.GetRequiredService<ISchemaIndexService>();
        var created = await indexes.CreateIndexAsync(new CreateSchemaIndexRequest
        {
            SchemaDefinitionItemId = (await StoredCustomerAsync()).ItemId,
            Fields = [new IndexFieldRequest { FieldName = "email" }, new IndexFieldRequest { FieldName = "name" }],
        }, Tenant, notify: false);
        created.IsSuccess.Should().BeTrue();
        (await IndexRowsAsync()).Should().Equal("code_1", "email_1", "email_1_name_1");
    }

    [Fact]
    public async Task V2FileWithoutIndexes_TurningAFlagOff_DropsOnlyThatFieldsOwnIndex()
    {
        // Example 7, H14, C11, C14
        await GivenTargetWithThreeIndexesAsync();
        var logsBefore = (await IndexChangeLogsAsync()).Count;
        var file = SchemaExchangeCodec.Write([CustomerDocument(emailUnique: false, codeUnique: true)], SchemaExportOption.Schema, DateTime.UtcNow);

        (await ImportAsync(file)).Should().Be(1);

        (await IndexRowsAsync()).Should().Equal("code_1", "email_1_name_1");
        (await MongoIndexesAsync()).Should().Equal("_id_", "code_1", "email_1_name_1", "location_2dsphere");
        (await IndexChangeLogsAsync()).Skip(logsBefore).Should().Equal(SchemaChangeType.SchemaIndexDelete);
        (await StoredCustomerAsync()).Fields.Single(f => f.Name == "email").IsUniqueData.Should().BeFalse();
        _notifier.Verify(n => n.NotifyChangedAsync(It.IsAny<SchemaDefinition>(), It.IsAny<SchemaChangeType>()), Times.Never);
    }

    [Fact]
    public async Task V2FileWithIndexes_ChangesNoIndex()
    {
        // C6
        await GivenTargetWithThreeIndexesAsync();
        var file = SchemaExchangeCodec.Write([CustomerDocument(emailUnique: false, codeUnique: false)], SchemaExportOption.Indexes, DateTime.UtcNow);

        await ImportAsync(file);

        (await IndexRowsAsync()).Should().Equal("code_1", "email_1", "email_1_name_1");
    }

    [Fact]
    public async Task StopBetweenTheDropAndTheUpsert_RedeliveryWritesTheSchema_WithoutAnotherIndexCall()
    {
        // C15
        await GivenTargetWithThreeIndexesAsync();
        var logsBefore = (await IndexChangeLogsAsync()).Count;
        var file = SchemaExchangeCodec.Write([CustomerDocument(emailUnique: false, codeUnique: true)], SchemaExportOption.Schema, DateTime.UtcNow);
        var stopping = StopAtFirstUpsert.Wrap(_repository);

        await FluentActions.Awaiting(() => ImportAsync(file, stopping)).Should().ThrowAsync<MongoException>();
        (await StoredCustomerAsync()).Fields.Single(f => f.Name == "email").IsUniqueData.Should().BeTrue("the schema was not written");
        (await IndexRowsAsync()).Should().Equal("code_1", "email_1_name_1");

        (await ImportAsync(file, stopping)).Should().Be(1);

        (await StoredCustomerAsync()).Fields.Single(f => f.Name == "email").IsUniqueData.Should().BeFalse();
        (await IndexRowsAsync()).Should().Equal("code_1", "email_1_name_1");
        (await IndexChangeLogsAsync()).Skip(logsBefore).Should().Equal(SchemaChangeType.SchemaIndexDelete);
    }

    /// <summary>The repository, except that its first UpsertManyAsync fails as if the job had stopped there.</summary>
    public class StopAtFirstUpsert : DispatchProxy
    {
        private IDbRepository _target = null!;
        private bool _stopped;

        public static IDbRepository Wrap(IDbRepository target)
        {
            var proxy = Create<IDbRepository, StopAtFirstUpsert>();
            ((StopAtFirstUpsert)(object)proxy)._target = target;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IDbRepository.UpsertManyAsync) && !_stopped)
            {
                _stopped = true;
                return Task.FromException<ActionResponse>(new MongoException("stopped before the schema upsert"));
            }

            try
            {
                return targetMethod.Invoke(_target, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                throw ex.InnerException;
            }
        }
    }
}
