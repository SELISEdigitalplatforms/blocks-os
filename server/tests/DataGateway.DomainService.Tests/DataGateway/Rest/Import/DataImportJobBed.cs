using System.Text;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.DataAccess;
using Blocks.Genesis;
using Blocks.Genesis.DataAccess.Rules;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Tests.Transactions;
using DataGateway.Rest.Entities;
using DataGateway.Rest.Import;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests.Rest.Import;

/// <summary>
/// The import job over the real engine and the real <see cref="MongoGatewayTransactions"/> of a
/// <see cref="TransactionTestBed"/>, with the schema <c>Product</c> (spec #385 §7): <c>Name</c> required on insert and
/// unique, <c>Price</c> Int, <c>ParentId</c> a reference to a Product's ItemId. The file is served from memory.
/// </summary>
internal sealed class DataImportJobBed
{
    public const string Tenant = TransactionTestBed.Tenant;
    public const string FileId = "file-1";
    public const string Collection = "Products";

    private readonly Mock<IEntityModelProvider> _models = new();

    public DataImportJobBed(IMongoDatabase db, Func<IGatewayDataEngine, IGatewayDataEngine>? wrap = null, List<FieldDefinitionResponse>? extraFields = null)
    {
        Tx = new TransactionTestBed(db);
        var name = Field("Name", isUnique: true);
        name.RequiredOn = RequiredOn.Insert;
        var parent = Field("ParentId");
        parent.ValidationRule = new DataValidation
        {
            FieldName = "ParentId",
            Validations = [new ValidationRule { Type = ValidationType.Reference, Value = "Product", IsActive = true }],
        };
        var schema = Schema(schemaName: "Product", collectionName: Collection,
            fields: [Field("ItemId"), name, Field("Price", "Int"), parent, .. extraFields ?? []]);
        schema.ItemId = "Product-id";
        Product = new EntityModel(schema, ReferenceTargets.Build([schema], strict: true, NullLogger.Instance));
        _models.Setup(m => m.GetAsync(Tenant, "Product")).ReturnsAsync(() => Product);

        RealEngine = Tx.Engine();
        Engine = wrap is null ? RealEngine : wrap(RealEngine);
        Files.Setup(f => f.ReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SchemaImportFileException("FILE_NOT_FOUND", 404));
    }

    public TransactionTestBed Tx { get; }
    public EntityModel? Product { get; set; }
    public MongoGatewayDataEngine RealEngine { get; }
    public IGatewayDataEngine Engine { get; }
    public Mock<IDataImportFileReader> Files { get; } = new();
    public ErrorRecordingLogger<DataImportJob> Logger { get; } = new();

    public DataImportJob Job() => new(_models.Object, Engine, RealEngine, Tx.Transactions, Files.Object, Logger);

    public void Serve(string json, string fileId = FileId) => Serve(Encoding.UTF8.GetBytes(json), fileId);

    public void Serve(byte[] content, string fileId = FileId) =>
        Files.Setup(f => f.ReadAsync(fileId, It.IsAny<CancellationToken>())).ReturnsAsync(content);

    public static DataImportEvent Event(string schemaName = "Product", string fileId = FileId) => new()
    {
        FileId = fileId,
        ProjectKey = Tenant,
        SchemaName = schemaName,
        MessageCoRelationId = "c-1",
        CallerUserId = "u1",
        CallerTenantId = "root-tenant",
        CallerOrganizationId = "org-1",
    };

    /// <summary>Runs the job as the worker does: in the message's context (the event's project).</summary>
    public Task<DataImportOutcome> RunAsync(DataImportEvent? importEvent = null)
    {
        SetContext(userId: "u1", tenantId: Tenant);
        return Job().RunAsync(importEvent ?? Event());
    }

    public long Count() => Tx.Count(Collection);

    public IMongoCollection<BsonDocument> Coll() => Tx.Coll(Collection);

    public List<BsonDocument> Stored() => Coll().Find(FilterDefinition<BsonDocument>.Empty).ToList();
}

/// <summary>An engine whose insert first runs <c>before</c> (a competing write while the import is in its transaction).</summary>
internal static class InterceptingEngine
{
    public static IGatewayDataEngine Before(IGatewayDataEngine inner, Func<Task> before)
    {
        var engine = new Mock<IGatewayDataEngine>(MockBehavior.Strict);
        engine.Setup(e => e.InsertManyAsync(It.IsAny<EntityModel>(), It.IsAny<InsertManyCommand>()))
            .Returns(async (EntityModel entity, InsertManyCommand command) =>
            {
                await before();
                return await inner.InsertManyAsync(entity, command);
            });
        return engine.Object;
    }
}
