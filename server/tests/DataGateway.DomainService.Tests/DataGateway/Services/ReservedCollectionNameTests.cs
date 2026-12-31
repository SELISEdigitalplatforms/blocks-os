using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Schemas;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Validators;
using FluentAssertions;
using FluentValidation.Results;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using DataGateway.DomainService.Tests.Infrastructure;

namespace DataGateway.DomainService.Tests.Services;

/// <summary>
/// A tenant Entity schema may not point at a platform collection (<see cref="ReservedCollectionNames"/>): creating
/// one or moving one onto it is refused, and the gateway never serves one that was saved before.
/// </summary>
[Collection("ContextSerial")]
public class ReservedCollectionNameTests
{
    private readonly Mock<IDbRepository> _repo = new();
    private readonly Mock<IRequestValidator> _validator = new();
    private readonly SchemaDefinitionService _service;

    public ReservedCollectionNameTests()
    {
        BlocksTestContext.Set();
        _validator.Setup(v => v.ValidateAsync(It.IsAny<CreateSchemaRequest>())).ReturnsAsync(new ValidationResult());
        _validator.Setup(v => v.ValidateAsync(It.IsAny<UpdateSchemaRequest>())).ReturnsAsync(new ValidationResult());
        _validator.Setup(v => v.ValidateAsync(It.IsAny<CreateSchemaDefinitionRequest>())).ReturnsAsync(new ValidationResult());
        _validator.Setup(v => v.ValidateAsync(It.IsAny<UpdateSchemaDefinitionRequest>())).ReturnsAsync(new ValidationResult());
        _repo.Setup(r => r.GetItemAsync(It.IsAny<FilterDefinition<SchemaDefinition>>(), "")).ReturnsAsync((SchemaDefinition?)null);
        _repo.Setup(r => r.GetItemsAsync<SchemaDefinition>(It.IsAny<FilterDefinition<BsonDocument>>(), null, null, 0, It.IsAny<int>(), ""))
            .ReturnsAsync(new List<SchemaDefinition>());
        _repo.Setup(r => r.InsertAsync(It.IsAny<SchemaDefinition>(), "")).ReturnsAsync((SchemaDefinition s, string _) => s);
        _repo.Setup(r => r.UpdateAsync(It.IsAny<SchemaDefinition>(), "")).ReturnsAsync(new ActionResponse { Acknowledged = true });
        var changeLog = new Mock<ISchemaChangeLogService>();
        var indexes = new Mock<ISchemaIndexService>();
        indexes.Setup(i => i.GetIndexesAsync(It.IsAny<string>()))
            .ReturnsAsync(new ServiceResponse<SchemaIndexListResponse>().SetSuccess(new SchemaIndexListResponse()));
        _service = new SchemaDefinitionService(_repo.Object, _validator.Object, changeLog.Object,
            new SchemaDefinitionReferenceHelper(_repo.Object, changeLog.Object), indexes.Object, NullLogger<SchemaDefinitionService>.Instance);
    }

    private static SchemaDefinition Stored(string id, string collection, SchemaType type = SchemaType.Entity) =>
        new() { ItemId = id, SchemaName = "Settings", CollectionName = collection, SchemaType = type };

    private void GivenStored(SchemaDefinition schema) =>
        _repo.Setup(r => r.GetItemAsync<SchemaDefinition>(schema.ItemId, "")).ReturnsAsync(schema);

    private Task<ServiceResponse<ActionResponse>> CreateAsync(string endpoint, string collection, SchemaType type = SchemaType.Entity) =>
        endpoint == "info"
            ? _service.CreateSchemaAsync(new CreateSchemaRequest { SchemaName = "Settings", CollectionName = collection, SchemaType = type })
            : _service.CreateSchemaDefinitionAsync(new CreateSchemaDefinitionRequest { SchemaName = "Settings", CollectionName = collection, SchemaType = type });

    private Task<ServiceResponse<ActionResponse>> UpdateAsync(string endpoint, string id, string collection, SchemaType type = SchemaType.Entity) =>
        endpoint == "info"
            ? _service.UpdateSchemaAsync(new UpdateSchemaRequest { ItemId = id, SchemaName = "Settings", CollectionName = collection, SchemaType = type })
            : _service.UpdateSchemaDefinitionAsync(new UpdateSchemaDefinitionRequest { ItemId = id, SchemaName = "Settings", CollectionName = collection, SchemaType = type });

    [Theory]
    [InlineData("info", "KeyValueStores")]
    [InlineData("define", "KeyValueStores")]
    [InlineData("info", " keyvaluestores ")]
    [InlineData("info", "Secrets")]
    [InlineData("define", " secrets ")]
    [InlineData("define", "DataServiceConfigurations")]
    [InlineData("info", "ScheduleExecutions")]
    [InlineData("define", "IdpAuthorizationCodes")]
    [InlineData("info", "RepositoryTokens")]
    [InlineData("define", "HostingProviders")]
    [InlineData("info", "BlocksLLMModelConfigs")]
    [InlineData("define", "CustomLLMModelConfigs")]
    [InlineData("info", "ToolUserSecrets")]
    [InlineData("define", "IntegrationCredentials")]
    [InlineData("info", "PaymentProviders")]
    [InlineData("define", "DriveConnections")]
    [InlineData("info", "CaptchaConfigurations")]
    [InlineData("define", "FirebaseConfiguration")]
    [InlineData("info", "BlocksWebhooks")]
    [InlineData("info", "ApiVerificationRules")]
    [InlineData("define", " apiverificationrules ")]
    [InlineData("define", "SecretAuditLogs")]
    public async Task Create_OnAPlatformCollection_Returns400_AndWritesNothing(string endpoint, string collection)
    {
        var result = await CreateAsync(endpoint, collection);

        result.IsSuccess.Should().BeFalse();
        result.HttpStatusCode.Should().Be(400);
        result.Message.Should().Be($"Collection name '{collection}' is reserved by a system entity");
        _repo.Verify(r => r.InsertAsync(It.IsAny<SchemaDefinition>(), ""), Times.Never);
    }

    [Theory]
    [InlineData("info")]
    [InlineData("define")]
    public async Task Create_OnATenantCollection_Succeeds(string endpoint)
    {
        var result = await CreateAsync(endpoint, "sb_Settingss");

        result.IsSuccess.Should().BeTrue();
        _repo.Verify(r => r.InsertAsync(It.Is<SchemaDefinition>(s => s.CollectionName == "sb_Settingss"), ""), Times.Once);
    }

    [Theory]
    [InlineData("info")]
    [InlineData("define")]
    public async Task Update_MovingAnEntityOntoAPlatformCollection_Returns400_AndLeavesItUnchanged(string endpoint)
    {
        GivenStored(Stored("s1", "sb_Settingss"));

        var result = await UpdateAsync(endpoint, "s1", "KeyValueStores");

        result.HttpStatusCode.Should().Be(400);
        result.Message.Should().Be("Collection name 'KeyValueStores' is reserved by a system entity");
        _repo.Verify(r => r.UpdateAsync(It.IsAny<SchemaDefinition>(), ""), Times.Never);
    }

    [Theory]
    [InlineData("info")]
    [InlineData("define")]
    public async Task Update_TurningADtoIntoAnEntityOnAPlatformCollection_Returns400(string endpoint)
    {
        // A Dto is never checked, so it must not become an Entity on the same collection without one.
        GivenStored(Stored("d1", "KeyValueStores", SchemaType.Dto));

        var result = await UpdateAsync(endpoint, "d1", "KeyValueStores");

        result.HttpStatusCode.Should().Be(400);
        _repo.Verify(r => r.UpdateAsync(It.IsAny<SchemaDefinition>(), ""), Times.Never);
    }

    [Theory]
    [InlineData("info")]
    [InlineData("define")]
    public async Task Update_AnEntityAlreadyOnTheCollection_KeepingIt_StaysEditable(string endpoint)
    {
        // Saved before the name was reserved: still editable (and still never served, see Assemble below).
        GivenStored(Stored("old", "KeyValueStores"));

        var result = await UpdateAsync(endpoint, "old", "KeyValueStores");

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Assemble_DropsEntitiesOnPlatformCollections_AndKeepsTheRest()
    {
        var source = new SchemaSource
        {
            SchemaDefinitions =
            [
                new SchemaDefinition { ItemId = "kvs", SchemaName = "Leak", CollectionName = "KeyValueStores", SchemaType = SchemaType.Entity, Fields = [new FieldDefinition { Name = "Key", Type = "String" }] },
                new SchemaDefinition { ItemId = "kvs2", SchemaName = "Leak2", CollectionName = " keyValueStores ", SchemaType = SchemaType.Entity, Fields = [new FieldDefinition { Name = "Key", Type = "String" }] },
                new SchemaDefinition { ItemId = "sec", SchemaName = "Leak3", CollectionName = "Secrets", SchemaType = SchemaType.Entity, Fields = [new FieldDefinition { Name = "SecretKey", Type = "String" }] },
                new SchemaDefinition { ItemId = "ten", SchemaName = "Leak4", CollectionName = "Tenants", SchemaType = SchemaType.Entity, Fields = [new FieldDefinition { Name = "Name", Type = "String" }] },
                new SchemaDefinition { ItemId = "hook", SchemaName = "Hook", CollectionName = "BlocksWebhooks", SchemaType = SchemaType.Entity, Fields = [new FieldDefinition { Name = "Url", Type = "String" }] },
                new SchemaDefinition { ItemId = "ord", SchemaName = "Order", CollectionName = "sb_Orders", SchemaType = SchemaType.Entity, Fields = [new FieldDefinition { Name = "Name", Type = "String" }] },
                new SchemaDefinition { ItemId = "dto", SchemaName = "Address", CollectionName = "", SchemaType = SchemaType.Dto, Fields = [new FieldDefinition { Name = "Street", Type = "String" }] },
            ],
        };

        var assembled = SchemaAssembler.Assemble(source);

        assembled.Select(s => s.SchemaName).Should().BeEquivalentTo("Order", "Address");
    }

    [Theory]
    [InlineData("KeyValueStores", true)]
    [InlineData("  KEYVALUESTORES ", true)]
    [InlineData("SchemaDefinitions", true)]
    [InlineData("Secrets", true)]
    [InlineData("Tenants", true)]
    [InlineData("sb_Secrets", false)]
    [InlineData("sb_KeyValueStores", false)]
    [InlineData("Orders", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Contains_MatchesTrimmedAndAnyCase(string? name, bool expected) =>
        ReservedCollectionNames.Contains(name).Should().Be(expected);
}
