using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models.Export;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Validators;
using FluentAssertions;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using Blocks.Genesis.DataAccess.Rules;

namespace DataGateway.DomainService.Tests;

/// <summary>Reference rules in an import file point at a schema by name: in the same file, or already in the project.</summary>
public class SchemaImportReferenceTests
{
    private readonly Mock<IDbRepository> _repo = new();

    private static string Render(FilterDefinition<SchemaDefinition> filter) =>
        filter.Render(new RenderArgs<SchemaDefinition>(BsonSerializer.SerializerRegistry.GetSerializer<SchemaDefinition>(), BsonSerializer.SerializerRegistry)).ToString();

    private void ProjectHas(params SchemaDefinition[] schemas) =>
        _repo.Setup(r => r.GetItemsAsync<SchemaDefinition, SchemaDefinition>(
                It.Is<FilterDefinition<SchemaDefinition>>(f => Render(f).Contains("SchemaName")), It.IsAny<SortDefinition<SchemaDefinition>?>(), ""))
            .ReturnsAsync(schemas.ToList());

    private static SchemaExportDocument Employee(string target, string? targetField = null, string sourceType = "String") => new()
    {
        SchemaName = "Employee",
        CollectionName = "Employees",
        SchemaType = SchemaType.Entity,
        Fields =
        [
            new ExportFieldDefinition
            {
                Name = "DepartmentId",
                Type = sourceType,
                ValidationRules = [new ExportValidationRule { Type = ValidationType.Reference, Value = target, SecondaryValue = targetField, IsActive = true }],
            },
        ],
    };

    private static SchemaExportDocument DepartmentDocument() => new()
    {
        SchemaName = "Department",
        CollectionName = "Departments",
        SchemaType = SchemaType.Entity,
        Fields = [new ExportFieldDefinition { Name = "Code", Type = "String" }],
    };

    private Task<List<string>> Validate(params SchemaExportDocument[] documents) =>
        new SchemaImportValidator(_repo.Object).ValidateAsync(documents.ToList());

    [Fact]
    public async Task AnExportedEntitysAccessLists_ImportBack_ButOperationAccessIsNoTypeForOtherFields()
    {
        // Every exported entity carries the base entity's Create/Read/Update/Delete (type OperationAccess).
        var exported = DepartmentDocument();
        exported.Fields.AddRange(new[] { "Create", "Read", "Update", "Delete" }.Select(n => new ExportFieldDefinition { Name = n, Type = "OperationAccess" }));
        (await Validate(exported)).Should().BeEmpty();

        ProjectHas();
        var misuse = DepartmentDocument();
        misuse.Fields.Add(new ExportFieldDefinition { Name = "Owners", Type = "OperationAccess" });
        (await Validate(misuse)).Should().ContainSingle().Which.Should().Contain("Type 'OperationAccess' is not a supported field type");
    }

    [Fact]
    public async Task TargetInTheSameFile_IsAccepted()
    {
        (await Validate(Employee("Department"), DepartmentDocument())).Should().BeEmpty();
        (await Validate(Employee("Department", "Code"), DepartmentDocument())).Should().BeEmpty();
    }

    [Fact]
    public async Task TargetAlreadyInTheProject_IsAccepted()
    {
        ProjectHas(new SchemaDefinition { SchemaName = "Department", SchemaType = SchemaType.Entity });

        (await Validate(Employee("Department"))).Should().BeEmpty();
    }

    [Fact]
    public async Task TargetNowhere_OrIncompatible_IsRefused()
    {
        ProjectHas();

        (await Validate(Employee("Department"))).Should().ContainSingle()
            .Which.Should().Contain("Reference to 'Department.ItemId'").And.Contain(ReferenceRuleCompatibility.TargetSchemaMustBeEntity);
        (await Validate(Employee("Department", "Missing"), DepartmentDocument())).Should().ContainSingle()
            .Which.Should().Contain(ReferenceRuleCompatibility.TargetFieldMustExist);
        (await Validate(Employee("Department", sourceType: "DateTime"), DepartmentDocument())).Should().ContainSingle()
            .Which.Should().Contain(ReferenceRuleCompatibility.SourceFieldNotSupported);
    }

    [Fact]
    public async Task InvalidDefaultValue_IsRefused_ValidOneIsAccepted()   // UC17
    {
        SchemaExportDocument WithAgeDefault(object value) => new()
        {
            SchemaName = "Employee", CollectionName = "Employees", SchemaType = SchemaType.Entity,
            Fields = [new ExportFieldDefinition { Name = "Age", Type = "Int", DefaultValue = new FieldDefaultValue { Kind = DefaultValueKind.Static, Value = value } }],
        };

        (await Validate(WithAgeDefault("abc"))).Should().ContainSingle().Which.Should().Be("Document[0].Age: \"abc\" is not a whole number");
        (await Validate(WithAgeDefault(30L))).Should().BeEmpty();
    }

    [Fact]
    public async Task ValidationVariable_ToAMissingProperty_IsRefused()
    {
        var doc = new SchemaExportDocument
        {
            SchemaName = "Employee", CollectionName = "Employees", SchemaType = SchemaType.Entity,
            Fields =
            [
                new ExportFieldDefinition
                {
                    Name = "EndDate", Type = "DateTime",
                    ValidationRules = [new ExportValidationRule { Type = ValidationType.GreaterThan, Value = "{{Employee.StartDate}}", IsActive = true, EvaluationVersion = 1 }],
                },
            ],
        };

        (await Validate(doc)).Should().ContainSingle().Which.Should().StartWith("Document[0].EndDate: Unknown property \"Employee.StartDate\"");
    }
}
