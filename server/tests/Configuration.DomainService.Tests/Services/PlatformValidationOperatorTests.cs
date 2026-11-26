using Blocks.Genesis.DataAccess.Rules;
using Blocks.Genesis.Entities.Data;
using Blocks.TestSupport;
using Configuration.DomainService.DataGateway.RequestModel;
using Configuration.DomainService.DataGateway.ResponseModel;
using Configuration.DomainService.DataGateway.Services;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using MongoDB.Driver;

namespace Configuration.DomainService.Tests.Services;

/// <summary>
/// Identity and Access > Data Access saves validation rules on system schemas (single and bulk). A condition or filter
/// with an operator outside Equal..Regex (Must (not) exist in, or any other value) is refused with Genesis'
/// <see cref="ValidationRuleCheck.OperatorNotAvailable"/>, as on every other validation save path; nothing is written.
/// </summary>
[Collection(MongoIntegrationCollection.Name)]
public sealed class PlatformValidationOperatorTests
{
    private readonly MongoIntegrationFixture _fixture;

    public PlatformValidationOperatorTests(MongoIntegrationFixture fixture) => _fixture = fixture;

    private IMongoCollection<SchemaDefinition> Schemas => _fixture.Collection<SchemaDefinition>("SchemaDefinitions");
    private IMongoCollection<DataValidation> Validations => _fixture.Collection<DataValidation>("DataValidations");

    private PlatformDataAccessService Service() => new(_fixture.DbContextProvider,
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [PlatformDataAccessService.RulesEnabledSetting] = "true",
            [PlatformDataAccessService.RulesIncludeWarnedSetting] = "true",
        }).Build());

    private async Task<string> InsertEmailTemplateAsync()
    {
        var id = Guid.NewGuid().ToString();
        await Schemas.InsertOneAsync(new SchemaDefinition
        {
            ItemId = id, SchemaName = "EmailTemplate", CollectionName = "EmailTemplates", SchemaType = SchemaType.Entity, IsSystemEntity = true,
            Fields = new[] { "Name", "TemplateSubject", "Language" }.Select(f => new FieldDefinition { Name = f, Type = "String" }).ToList(),
        });
        return id;
    }

    public static TheoryData<PolicyOperator> NonLegacyOperators() => new()
    {
        PolicyOperator.EXISTS_IN, PolicyOperator.NOT_EXISTS_IN, (PolicyOperator)42,
    };

    private static PolicyRuleGroup Where(string field, PolicyOperator op) => new()
    {
        Rules = [new PolicyRule { LeftSource = ConditionSource.SCHEMA_FIELD, LeftOperand = field, Operator = op, RightSource = ConditionSource.STATIC_VALUE, StaticValue = "x" }],
    };

    private static IEnumerable<ValidationRule> RulesUsing(PolicyOperator op) =>
    [
        new ValidationRule { Type = ValidationType.NotEmpty, When = Where("Name", op) },
        new ValidationRule { Type = ValidationType.NotEmpty, When = new PolicyRuleGroup { NestedGroups = [Where("Name", op)] } },
        new ValidationRule { Type = ValidationType.Reference, Value = "EmailTemplate", SecondaryValue = "Name", TargetFilter = Where("Name", op) },
    ];

    [Theory]
    [MemberData(nameof(NonLegacyOperators))]
    public async Task SaveValidation_AnOperatorOutsideEqualToRegex_IsRefused_NothingWritten(PolicyOperator op)
    {
        var id = await InsertEmailTemplateAsync();
        foreach (var rule in RulesUsing(op))
        {
            var result = await Service().SaveValidationAsync(
                new SavePlatformValidationRequest { SchemaId = id, FieldName = "TemplateSubject", Validations = [rule] }, CancellationToken.None);

            result.Outcome.Should().Be(PlatformDataAccessOutcome.Refused);
            result.Errors!.Values.Should().Equal(ValidationRuleCheck.OperatorNotAvailable);
        }
        (await Validations.CountDocumentsAsync(v => v.SchemaId == id)).Should().Be(0);
    }

    [Theory]
    [MemberData(nameof(NonLegacyOperators))]
    public async Task BulkValidation_AnOperatorOutsideEqualToRegex_IsRefused_NothingWritten(PolicyOperator op)
    {
        var id = await InsertEmailTemplateAsync();
        foreach (var rule in RulesUsing(op))
        {
            var result = await Service().BulkValidationAsync(
                new BulkPlatformValidationRequest { SchemaIds = [id], FieldNames = ["Language"], Validations = [rule], Replace = true },
                CancellationToken.None);

            result.Outcome.Should().Be(PlatformDataAccessOutcome.Refused);
            result.Errors!.Values.Should().Equal(ValidationRuleCheck.OperatorNotAvailable);
        }
        (await Validations.CountDocumentsAsync(v => v.SchemaId == id)).Should().Be(0);
    }

    [Fact]
    public async Task AnOlderRule_StillSaves_OnBothPaths()
    {
        var id = await InsertEmailTemplateAsync();
        var maxLength = new ValidationRule { Type = ValidationType.MaxLength, Value = 80 };

        (await Service().SaveValidationAsync(new SavePlatformValidationRequest { SchemaId = id, FieldName = "TemplateSubject", Validations = [maxLength] }, CancellationToken.None))
            .Outcome.Should().Be(PlatformDataAccessOutcome.Ok);
        (await Service().BulkValidationAsync(
                new BulkPlatformValidationRequest { SchemaIds = [id], FieldNames = ["Language"], Validations = [new ValidationRule { Type = ValidationType.NotEmpty }] },
                CancellationToken.None))
            .Outcome.Should().Be(PlatformDataAccessOutcome.Ok);
        (await Validations.CountDocumentsAsync(v => v.SchemaId == id)).Should().Be(2);
    }
}
