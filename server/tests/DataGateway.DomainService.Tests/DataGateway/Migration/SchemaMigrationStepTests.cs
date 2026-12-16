using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Migration;
using Blocks.Genesis;
using Blocks.Genesis.DataAccess.Rules;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Mappers;
using DataGateway.DomainService.Migration;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Models.Export;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Tests.Infrastructure;
using DataGateway.DomainService.Validators;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;

namespace DataGateway.DomainService.Tests.Migration;

/// <summary>
/// The schemas step of an environment migration: the export (mocked) in the source, the real analysis and reviewed
/// import in the target over a mocked repository holding the target's state.
/// </summary>
[Collection("ContextSerial")]
public sealed class SchemaMigrationStepTests : IDisposable
{
    private const string Source = "source";
    private const string Target = "target";

    private readonly Mock<IDbRepository> _repo = new();
    private readonly Mock<ISchemaExportService> _export = new();
    private readonly List<SchemaDefinition> _stored = [];
    private readonly List<DataAccessPolicy> _policies = [];
    private readonly List<DataValidation> _validations = [];
    private readonly List<SchemaDefinition> _upserted = [];
    private readonly List<DataAccessPolicy> _insertedPolicies = [];
    private readonly ServiceProvider _target;
    private readonly SchemaMigrationStep _step;

    public SchemaMigrationStepTests()
    {
        BlocksTestContext.Set(tenantId: Target);
        _repo.Setup(r => r.GetItemsAsync<SchemaDefinition, SchemaDefinition>(It.IsAny<FilterDefinition<SchemaDefinition>>(), It.IsAny<SortDefinition<SchemaDefinition>?>(), It.IsAny<string>()))
            .ReturnsAsync((FilterDefinition<SchemaDefinition> filter, SortDefinition<SchemaDefinition>? _, string _) =>
            {
                var rendered = Render(filter).ToString();
                if (rendered.Contains("\"IsSystemEntity\" : true", StringComparison.Ordinal))
                    return [];
                if (rendered.Contains("$or", StringComparison.Ordinal))
                    return _stored.Select(Copy).ToList();
                return _stored.Where(s => rendered.Contains($"\"{s.SchemaName}\"", StringComparison.Ordinal)).Select(Copy).ToList();
            });
        _repo.Setup(r => r.GetItemsAsync<DataAccessPolicy, DataAccessPolicy>(It.IsAny<FilterDefinition<DataAccessPolicy>>(), It.IsAny<SortDefinition<DataAccessPolicy>?>(), It.IsAny<string>()))
            .ReturnsAsync(() => _policies.Select(Copy).ToList());
        _repo.Setup(r => r.GetItemsAsync<DataValidation, DataValidation>(It.IsAny<FilterDefinition<DataValidation>>(), It.IsAny<SortDefinition<DataValidation>?>(), It.IsAny<string>()))
            .ReturnsAsync(() => _validations.Select(Copy).ToList());
        _repo.Setup(r => r.GetItemsAsync<SchemaIndexDefinition, SchemaIndexDefinition>(It.IsAny<FilterDefinition<SchemaIndexDefinition>>(), It.IsAny<SortDefinition<SchemaIndexDefinition>?>(), It.IsAny<string>()))
            .ReturnsAsync([]);
        _repo.Setup(r => r.UpsertAsync(It.IsAny<SchemaDefinition>(), Target))
            .Callback((SchemaDefinition s, string _) => _upserted.Add(s))
            .ReturnsAsync(new ActionResponse());
        _repo.Setup(r => r.InsertManyAsync(It.IsAny<List<DataAccessPolicy>>(), Target))
            .Callback((List<DataAccessPolicy> p, string _) => _insertedPolicies.AddRange(p))
            .ReturnsAsync((List<DataAccessPolicy> p, string _) => p);

        var validator = new SchemaImportValidator(_repo.Object);
        var analyzer = new SchemaImportAnalyzer(_repo.Object, validator, Mock.Of<ISchemaImportDuplicateChecker>(MockBehavior.Strict));
        var indexes = new ServiceCollection().AddSingleton(Mock.Of<ISchemaIndexService>()).BuildServiceProvider();
        _target = new ServiceCollection()
            .AddSingleton(analyzer)
            .AddSingleton<ISchemaImportService>(new SchemaImportService(Mock.Of<IMessageClient>(), _repo.Object, NullLogger<SchemaImportService>.Instance,
                validator, indexes.GetRequiredService<IServiceScopeFactory>(), analyzer))
            .BuildServiceProvider();
        var source = new ServiceCollection().AddSingleton(_export.Object).BuildServiceProvider();
        _step = new SchemaMigrationStep(new FakePlaces(new Dictionary<string, IServiceProvider> { [Source] = source, [Target] = _target }));

        GivenSourceAndTarget();
    }

    public void Dispose()
    {
        _target.Dispose();
        BlocksTestContext.Clear();
        GC.SuppressFinalize(this);
    }

    private static BsonDocument Render<T>(FilterDefinition<T> filter) =>
        filter.Render(new RenderArgs<T>(BsonSerializer.SerializerRegistry.GetSerializer<T>(), BsonSerializer.SerializerRegistry));

    private static T Copy<T>(T value) => BsonSerializer.Deserialize<T>(value.ToBsonDocument());

    private static PolicyRuleGroup Plain() =>
        new() { Rules = [new PolicyRule { LeftOperand = "name", Operator = PolicyOperator.EQUAL, StaticValue = "x" }] };

    private static ExportAccessPolicy Policy(string name) =>
        new() { PolicyName = name, PolicyType = PolicyType.RLS, Operation = PolicyOperation.READ, RuleGroup = Plain(), IsAllowPolicy = true };

    private static SchemaExportDocument Doc(string name, params string[] fields) => new()
    {
        SchemaName = name,
        CollectionName = name + "s",
        SchemaType = SchemaType.Entity,
        Fields = fields.Select(f => new ExportFieldDefinition { Name = f, Type = "String" }).ToList(),
        Indexes = [],
    };

    /// <summary>A stored schema exactly as the import would store this document, with a policy only the target has.</summary>
    private void Store(SchemaExportDocument doc, string id)
    {
        var schema = doc.MapToSchemaDefinition();
        schema.ItemId = id;
        schema.AddDefaultFields();
        _stored.Add(schema);
        _policies.Add(new DataAccessPolicy
        {
            ItemId = id + "-target-only", PolicyName = "targetOnly", PolicyType = PolicyType.RLS, Operation = PolicyOperation.READ,
            SchemaId = id, SchemaName = doc.SchemaName, FieldNames = [], RuleGroup = Plain(), Priority = 1, IsAllowPolicy = true, PolicyDescription = string.Empty,
        });
    }

    /// <summary>
    /// Source: Tag (new here), Order (changed: a new field and a new policy), Customer (same, but the target has an extra
    /// policy), Dup twice (blocked). Target: Order and Customer, each with a policy the source does not have, and a
    /// validation row on a field the file does not have.
    /// </summary>
    private void GivenSourceAndTarget()
    {
        Store(Doc("Order", "name"), "o1");
        Store(Doc("Customer", "name"), "c1");
        _validations.Add(new DataValidation { ItemId = "v1", SchemaId = "o1", FieldName = "legacy", Validations = [new ValidationRule { Type = ValidationType.NotEmpty, IsActive = true }] });

        var order = Doc("Order", "name", "total");
        order.RowLevelPolicies = [Policy("fromSource")];
        var bytes = SchemaExchangeCodec.Write([Doc("Tag", "label"), order, Doc("Customer", "name"), Doc("Dup", "a"), Doc("Dup", "b")],
            SchemaExportOption.All, new DateTime(2026, 12, 16, 0, 0, 0, DateTimeKind.Utc));
        _export.Setup(e => e.BuildExportBytesAsync(It.Is<SchemaExportEvent>(x => x.ProjectKey == Source && x.ExportOption == SchemaExportOption.All)))
            .ReturnsAsync((bytes, "schemas.json"));
    }

    private static TransferMigrationRun Run(bool updateExisting) => new(Source, Target, updateExisting, CopySecrets: false, JobId: "job-1");

    private void VerifyNothingDeleted()
    {
        _repo.Verify(r => r.DeleteManyAsync(It.IsAny<FilterDefinition<DataAccessPolicy>>(), It.IsAny<string>()), Times.Never);
        _repo.Verify(r => r.DeleteManyAsync(It.IsAny<FilterDefinition<DataValidation>>(), It.IsAny<string>()), Times.Never);
        _repo.Verify(r => r.DeleteManyAsync(It.IsAny<FilterDefinition<SchemaDefinition>>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Review_UpdateOff_CountsNewOnly_ChangedAndTargetOnlyExtrasAreUnchanged()
    {
        var review = await _step.ReviewAsync(Run(updateExisting: false), CancellationToken.None);

        review.Area.Should().Be("schemas");
        review.Should().BeEquivalentTo(new { New = 1, Update = 0, Unchanged = 2, Blocked = 2 });
        review.Issues.Should().HaveCount(2).And.OnlyContain(i => i.Name == "Dup" && i.Code == DataTransferCodes.DuplicateInFile);
        _upserted.Should().BeEmpty();
    }

    [Fact]
    public async Task Review_UpdateOn_ChangedIsAnUpdate_OnlyTargetOnlyPolicyIsNot()
    {
        var review = await _step.ReviewAsync(Run(updateExisting: true), CancellationToken.None);

        // Customer differs only by the target's own policy, which the migration keeps: nothing to update.
        review.Should().BeEquivalentTo(new { New = 1, Update = 1, Unchanged = 1, Blocked = 2 });
    }

    [Fact]
    public async Task Apply_UpdateOn_CreatesNew_UpdatesChanged_DeletesNothing()
    {
        var result = await _step.ApplyAsync(Run(updateExisting: true), CancellationToken.None);

        result.Should().BeEquivalentTo(new { Format = "schemas", Created = 1, Updated = 1, Skipped = 3, Failed = 0 });
        result.Rows.Select(r => (r.Name, r.Outcome, r.ReasonCode)).Should().Equal(
            ("Tag", ImportResultRow.OutcomeCreated, null),
            ("Order", ImportResultRow.OutcomeUpdated, null),
            ("Customer", ImportResultRow.OutcomeSkipped, DataTransferCodes.SkippedByUser),
            ("Dup", ImportResultRow.OutcomeSkipped, DataTransferCodes.DuplicateInFile),
            ("Dup", ImportResultRow.OutcomeSkipped, DataTransferCodes.DuplicateInFile));
        _upserted.Select(s => s.SchemaName).Should().BeEquivalentTo("Tag", "Order");
        _upserted.Single(s => s.SchemaName == "Order").Fields.Select(f => f.Name).Should().Contain("total");
        _insertedPolicies.Select(p => p.PolicyName).Should().Equal("fromSource");
        VerifyNothingDeleted();
    }

    [Fact]
    public async Task Apply_UpdateOff_CreatesNewOnly()
    {
        var result = await _step.ApplyAsync(Run(updateExisting: false), CancellationToken.None);

        result.Should().BeEquivalentTo(new { Created = 1, Updated = 0, Skipped = 4 });
        _upserted.Select(s => s.SchemaName).Should().Equal("Tag");
        VerifyNothingDeleted();
    }

    [Fact]
    public async Task Import_WithoutNeverDelete_StillMakesPoliciesAndValidationsMatchTheFile()
    {
        // The console import (NeverDelete false, the default) is unchanged: the target-only rows are deleted.
        var bytes = (await _export.Object.BuildExportBytesAsync(new SchemaExportEvent { FileId = "f", ProjectKey = Source, ExportOption = SchemaExportOption.All })).JsonBytes;
        var file = SchemaExchangeCodec.Read(bytes);
        SchemaImportAnalyzer.Prepare(file);
        var analysis = await _target.GetRequiredService<SchemaImportAnalyzer>().AnalyzeAsync(file, Target, runDuplicateChecks: false);
        var order = analysis.Rows.Single(r => r.SchemaName == "Order");

        await _target.GetRequiredService<ISchemaImportService>().ImportAsync(new SchemaImportEvent
        {
            FileId = "f",
            ProjectKey = Target,
            ContentHash = file.ContentHash,
            Items =
            [
                new SchemaImportEventItem
                {
                    SchemaName = "Order",
                    ExpectedFingerprint = order.CurrentFingerprint,
                    ExpectedParts = new SchemaImportPartHashes
                    {
                        Schema = order.Current.Schema, Policies = order.Current.Policies, Validations = order.Current.Validations, Indexes = order.Current.Indexes,
                    },
                },
            ],
        }, bytes);

        _repo.Verify(r => r.DeleteManyAsync(It.IsAny<FilterDefinition<DataAccessPolicy>>(), Target), Times.Once);
        _repo.Verify(r => r.DeleteManyAsync(It.IsAny<FilterDefinition<DataValidation>>(), Target), Times.Once);
    }

    [Fact]
    public void WritesSomething_IgnoresRemovedPoliciesIndexesAndRulesOfFieldsNotInTheFile()
    {
        var row = new SchemaImportAnalysisRow();
        row.IncomingValidations["name"] = [];
        row.Changes.AddRange(
        [
            new Models.Import.SchemaImportChange { Field = "policy:rls:p:READ", Kind = Models.Import.SchemaImportChangeKind.Removed },
            new Models.Import.SchemaImportChange { Field = "index:ix", Kind = Models.Import.SchemaImportChangeKind.Removed },
            new Models.Import.SchemaImportChange { Field = "validation:legacy:NotEmpty", Kind = Models.Import.SchemaImportChangeKind.Removed },
        ]);
        SchemaMigrationStep.WritesSomething(row).Should().BeFalse();

        row.Changes.Add(new Models.Import.SchemaImportChange { Field = "validation:name:NotEmpty", Kind = Models.Import.SchemaImportChangeKind.Removed });
        SchemaMigrationStep.WritesSomething(row).Should().BeTrue();
    }

    /// <summary>Runs the work with the provider of the named environment.</summary>
    private sealed class FakePlaces(Dictionary<string, IServiceProvider> providers) : ITransferMigrationPlaces
    {
        public Task<T> InAsync<T>(string tenantId, Func<IServiceProvider, Task<T>> work) => work(providers[tenantId]);
    }
}
