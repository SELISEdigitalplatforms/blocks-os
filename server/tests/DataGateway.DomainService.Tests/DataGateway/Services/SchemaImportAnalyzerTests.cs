using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.Genesis;
using Blocks.Genesis.DataAccess.Rules;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Mappers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Models.Export;
using DataGateway.DomainService.Models.Import;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Services;
using DataGateway.DomainService.Validators;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;

namespace DataGateway.DomainService.Tests.Services;

/// <summary>
/// <see cref="SchemaImportAnalyzer"/> (spec #99 §5, §6.1, §12): statuses, matching keys, fingerprints, requires,
/// reason codes, the D19 unique-index rule and the preview's duplicate-check budget, against a mocked project.
/// </summary>
public class SchemaImportAnalyzerTests
{
    private const string Tenant = "p";

    private readonly Mock<IDbRepository> _repo = new();
    private readonly FakeDuplicateChecker _checker;
    private readonly FakeClock _clock = new();

    // The project, answered as copies (as MongoDB does), so what the analysis changes never changes what is stored.
    private readonly List<SchemaDefinition> _schemas = [];
    private readonly List<DataAccessPolicy> _policies = [];
    private readonly List<DataValidation> _validations = [];
    private readonly List<SchemaIndexDefinition> _indexes = [];
    private readonly List<string> _schemaReads = [];

    public SchemaImportAnalyzerTests()
    {
        _checker = new FakeDuplicateChecker(_clock);
        _repo.Setup(r => r.GetItemsAsync<SchemaDefinition, SchemaDefinition>(It.IsAny<FilterDefinition<SchemaDefinition>>(), It.IsAny<SortDefinition<SchemaDefinition>?>(), It.IsAny<string>()))
            .ReturnsAsync((FilterDefinition<SchemaDefinition> filter, SortDefinition<SchemaDefinition>? _, string _) =>
            {
                var rendered = Render(filter).ToString();
                _schemaReads.Add(rendered);
                if (rendered.Contains("\"IsSystemEntity\" : true", StringComparison.Ordinal))
                    return _schemas.Where(s => s.IsSystemEntity).Select(Copy).ToList();
                var tenant = _schemas.Where(s => !s.IsSystemEntity || !rendered.Contains("\"IsSystemEntity\" : { \"$ne\" : true }", StringComparison.Ordinal));
                // The collection-name read (the only one with $or) and the exporter's unnamed read get every stored
                // schema; the others their names.
                if (rendered.Contains("$or", StringComparison.Ordinal) || !rendered.Contains("\"SchemaName\"", StringComparison.Ordinal))
                    return tenant.Select(Copy).ToList();
                return tenant.Where(s => rendered.Contains($"\"{s.SchemaName}\"", StringComparison.Ordinal)).Select(Copy).ToList();
            });
        _repo.Setup(r => r.GetItemsAsync<DataAccessPolicy, DataAccessPolicy>(It.IsAny<FilterDefinition<DataAccessPolicy>>(), It.IsAny<SortDefinition<DataAccessPolicy>?>(), It.IsAny<string>()))
            .ReturnsAsync(() => _policies.Select(Copy).ToList());
        _repo.Setup(r => r.GetItemsAsync<DataValidation, DataValidation>(It.IsAny<FilterDefinition<DataValidation>>(), It.IsAny<SortDefinition<DataValidation>?>(), It.IsAny<string>()))
            .ReturnsAsync(() => _validations.Select(Copy).ToList());
        _repo.Setup(r => r.GetItemsAsync<SchemaIndexDefinition, SchemaIndexDefinition>(It.IsAny<FilterDefinition<SchemaIndexDefinition>>(), It.IsAny<SortDefinition<SchemaIndexDefinition>?>(), It.IsAny<string>()))
            .ReturnsAsync(() => _indexes.Select(Copy).ToList());
    }

    // ── Fixtures ──

    private SchemaImportAnalyzer Analyzer(IConfiguration? configuration = null) =>
        new(_repo.Object, new SchemaImportValidator(_repo.Object), _checker, configuration ?? Config(null), _clock);

    private static IConfiguration Config(string? budget) =>
        new ConfigurationBuilder().AddInMemoryCollection(
            budget is null ? [] : new Dictionary<string, string?> { [SchemaImportAnalyzer.DuplicateCheckBudgetKey] = budget }).Build();

    private static T Copy<T>(T value) => BsonSerializer.Deserialize<T>(value.ToBsonDocument());

    private static BsonDocument Render<T>(FilterDefinition<T> filter) =>
        filter.Render(new RenderArgs<T>(BsonSerializer.SerializerRegistry.GetSerializer<T>(), BsonSerializer.SerializerRegistry));

    private static FieldDefinition Field(string name, string type = "String", bool unique = false, RequiredOn required = RequiredOn.None) =>
        new() { Name = name, Type = type, IsUniqueData = unique, RequiredOn = required, Description = string.Empty };

    /// <summary>A stored tenant Entity as the schema API stores it: with the base entity's default fields.</summary>
    private SchemaDefinition StoreEntity(string name, string id, params FieldDefinition[] fields)
    {
        var schema = new SchemaDefinition { ItemId = id, SchemaName = name, CollectionName = name + "s", SchemaType = SchemaType.Entity, Fields = [.. fields] };
        schema.AddDefaultFields();
        _schemas.Add(schema);
        return schema;
    }

    private static ExportFieldDefinition ExportField(string name, string type = "String", bool unique = false) =>
        new() { Name = name, Type = type, IsUniqueData = unique };

    private static SchemaExportDocument EntityDoc(string name, params ExportFieldDefinition[] fields) =>
        new() { SchemaName = name, CollectionName = name + "s", SchemaType = SchemaType.Entity, Fields = [.. fields] };

    private static SchemaExportDocument DtoDoc(string name, params ExportFieldDefinition[] fields) =>
        new() { SchemaName = name, SchemaType = SchemaType.Dto, Fields = [.. fields] };

    /// <summary>The stored schemas as an export writes their documents (with the stored policies, rules and index rows).</summary>
    private List<SchemaExportDocument> ExportDocs(SchemaExportOption option) =>
        _schemas.Where(s => !s.IsSystemEntity).Select(Copy).ToList()
            .MapToExportDocuments(_policies.Select(Copy).ToList(), _validations.Select(Copy).ToList(), option, _indexes.Select(Copy).ToList());

    private static SchemaExportFile V2(SchemaExportOption option, List<SchemaExportDocument> docs)
    {
        if (option.HasFlag(SchemaExportOption.Indexes))
            foreach (var doc in docs)
                doc.Indexes ??= [];
        var file = SchemaExchangeCodec.Read(SchemaExchangeCodec.Write(docs, option, new DateTime(2026, 11, 25, 0, 0, 0, DateTimeKind.Utc)));
        SchemaImportAnalyzer.Prepare(file);
        return file;
    }

    private static SchemaExportFile V2(SchemaExportOption option, params SchemaExportDocument[] docs) => V2(option, docs.ToList());

    /// <summary>A version 1 file: the bare array, without RequiredOn (older files never carried it) or indexes.</summary>
    private static SchemaExportFile Legacy(List<SchemaExportDocument> docs)
    {
        foreach (var doc in docs)
        {
            doc.Indexes = null;
            foreach (var field in doc.Fields)
                field.RequiredOn = RequiredOn.None;
        }

        var file = SchemaExchangeCodec.Read(JsonSerializer.SerializeToUtf8Bytes(docs));
        file.IsLegacy.Should().BeTrue();
        SchemaImportAnalyzer.Prepare(file);
        return file;
    }

    private static SchemaExportFile Legacy(params SchemaExportDocument[] docs) => Legacy(docs.ToList());

    private Task<SchemaImportAnalysis> AnalyzeAsync(SchemaExportFile file, bool runDuplicateChecks = false, IConfiguration? configuration = null) =>
        Analyzer(configuration).AnalyzeAsync(file, Tenant, runDuplicateChecks);

    private static PolicyRuleGroup Plain(string value = "x") =>
        new() { Rules = [new PolicyRule { LeftOperand = "name", Operator = PolicyOperator.EQUAL, StaticValue = value }] };

    private static PolicyRule Where(string field, string authName) =>
        new() { LeftSource = ConditionSource.SCHEMA_FIELD, LeftOperand = field, Operator = PolicyOperator.EQUAL, RightSource = ConditionSource.AUTH, RightOperand = authName };

    private static PolicyRuleGroup Lookup(string left, string schema, string field, PolicyRule? where = null) => new()
    {
        Rules =
        [
            new PolicyRule
            {
                LeftSource = ConditionSource.SCHEMA_FIELD, LeftOperand = left, Operator = PolicyOperator.EXISTS_IN,
                Reference = new PolicyReference { SchemaName = schema, FieldName = field, Filter = where is null ? null : new PolicyRuleGroup { Rules = [where] } },
            },
        ],
    };

    private DataAccessPolicy StorePolicy(string name, PolicyOperation operation, PolicyType type = PolicyType.RLS, string schemaId = "o1", string schemaName = "Order", int priority = 1, string[]? fields = null)
    {
        var policy = new DataAccessPolicy
        {
            ItemId = Guid.NewGuid().ToString(), PolicyName = name, PolicyType = type, Operation = operation, SchemaId = schemaId, SchemaName = schemaName,
            FieldNames = fields ?? [], RuleGroup = Plain(), Priority = priority, IsAllowPolicy = true, PolicyDescription = string.Empty,
        };
        _policies.Add(policy);
        return policy;
    }

    private DataValidation StoreRules(string schemaId, string field, params ValidationRule[] rules)
    {
        var row = new DataValidation { ItemId = Guid.NewGuid().ToString(), SchemaId = schemaId, FieldName = field, Validations = [.. rules] };
        _validations.Add(row);
        return row;
    }

    private SchemaIndexDefinition StoreIndex(string schemaId, string name, bool unique, params (string Field, int Direction)[] fields)
    {
        var index = new SchemaIndexDefinition
        {
            ItemId = Guid.NewGuid().ToString(), SchemaDefinitionItemId = schemaId, Name = name, IsUnique = unique,
            Fields = fields.Select(f => new IndexFieldSpec { FieldName = f.Field, Direction = f.Direction }).ToList(),
        };
        _indexes.Add(index);
        return index;
    }

    private static ValidationRule Rule(ValidationType type, object? value = null, string? message = null) =>
        new() { Type = type, Value = value, ErrorMessage = message, IsActive = true };

    /// <summary>Order (o1): email unique with its auto-managed index, name with RLS, CLS, rules and an index.</summary>
    private void GivenFullOrder()
    {
        StoreEntity("Order", "o1", Field("email", unique: true), Field("name", required: RequiredOn.Both));
        StorePolicy("p1", PolicyOperation.READ);
        StorePolicy("p2", PolicyOperation.EDIT);
        StorePolicy("c1", PolicyOperation.READ, PolicyType.CLS, fields: ["name"]);
        StoreRules("o1", "name", Rule(ValidationType.NotEmpty), Rule(ValidationType.Regex, "^a", "starts with a"));
        StoreIndex("o1", "email_1", true, ("email", 1));
        StoreIndex("o1", "name_-1", false, ("name", -1));
    }

    private static List<string> Fields(SchemaImportAnalysisRow row) => row.Changes.Select(c => c.Field).ToList();

    private static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    // ── Statuses (H2, H3) ──

    [Fact]
    public async Task Analyze_NoStoredMatch_RowIsNew_FingerprintNull_H2()
    {
        var analysis = await AnalyzeAsync(V2(SchemaExportOption.All, EntityDoc("Order", ExportField("email"))));

        var row = analysis.Rows.Should().ContainSingle().Subject;
        row.Status.Should().Be(SchemaImportStatus.New);
        row.ReasonCode.Should().BeNull();
        row.CurrentFingerprint.Should().BeNull();
        row.Reasons.Should().BeEmpty();
        analysis.ToPreview().Rows.Single().CurrentFingerprint.Should().BeNull();
    }

    [Theory]
    [InlineData(SchemaExportOption.Schema)]
    [InlineData(SchemaExportOption.AccessPolicies)]
    [InlineData(SchemaExportOption.ValidationRules)]
    [InlineData(SchemaExportOption.Indexes)]
    [InlineData(SchemaExportOption.All)]
    public async Task Analyze_ExportOfTheStoredState_IsSame_WithNoChanges_H3(SchemaExportOption option)
    {
        GivenFullOrder();
        // The real exporter over the same project, so "same" means what an export writes.
        var exporter = new SchemaExportService(Mock.Of<IMessageClient>(), _repo.Object, NullLogger<SchemaExportService>.Instance);
        var (bytes, _) = await exporter.BuildExportBytesAsync(new SchemaExportEvent { FileId = "f1", ProjectKey = Tenant, ExportOption = option });
        var file = SchemaExchangeCodec.Read(bytes);
        SchemaImportAnalyzer.Prepare(file);

        var analysis = await AnalyzeAsync(file);

        var row = analysis.Rows.Should().ContainSingle().Subject;
        row.Reasons.Should().BeEmpty();
        row.Changes.Should().BeEmpty();
        row.UniqueIndexOps.Should().BeEmpty();
        row.Status.Should().Be(SchemaImportStatus.Same);
        row.CurrentFingerprint.Should().NotBeNull();
        row.Current.Should().BeEquivalentTo(row.IncomingParts);
    }

    [Fact]
    public async Task Analyze_LegacyExportOfTheStoredState_IsSame_H3()
    {
        GivenFullOrder();

        var analysis = await AnalyzeAsync(Legacy(ExportDocs(SchemaExportOption.AccessPolicies | SchemaExportOption.ValidationRules)));

        var row = analysis.Rows.Single();
        row.Changes.Should().BeEmpty();
        row.Status.Should().Be(SchemaImportStatus.Same);
    }

    [Fact]
    public async Task Analyze_OrderOnlyDifferences_AreSame_H3()
    {
        GivenFullOrder();
        StoreIndex("o1", "email_1_name_1", false, ("email", 1), ("name", 1));
        var docs = ExportDocs(SchemaExportOption.All);
        var doc = docs.Single();
        doc.Fields.Reverse();
        doc.RowLevelPolicies.Reverse();
        doc.Indexes!.Reverse();
        doc.Fields.Single(f => f.Name == "name").ValidationRules!.Reverse();

        var row = (await AnalyzeAsync(V2(SchemaExportOption.All, docs))).Rows.Single();

        row.Changes.Should().BeEmpty();
        row.Status.Should().Be(SchemaImportStatus.Same);
    }

    [Fact]
    public async Task Analyze_SchemaAndFieldDifferences_RowIsChanged_WithOneChangePerProperty_D16()
    {
        StoreEntity("Order", "o1", Field("email"), Field("gone"));
        var doc = ExportDocs(SchemaExportOption.Schema).Single();
        doc.Description = "Orders of customers";
        doc.ReadAccessLevel = doc.ReadAccessLevel == SchemaAccessLevel.Custom ? SchemaAccessLevel.Public : SchemaAccessLevel.Custom;
        doc.Fields.RemoveAll(f => f.Name == "gone");
        doc.Fields.Single(f => f.Name == "email").Type = "Int";
        doc.Fields.Single(f => f.Name == "email").IsPIIData = true;
        doc.Fields.Add(ExportField("added"));

        var row = (await AnalyzeAsync(V2(SchemaExportOption.Schema, doc))).Rows.Single();

        row.Status.Should().Be(SchemaImportStatus.Changed);
        Fields(row).Should().BeEquivalentTo("schema:description", "access:read", "field:gone", "field:added", "field:email.type", "field:email.isPIIData");
        row.Changes.Single(c => c.Field == "field:gone").Should().Match<SchemaImportChange>(c => c.Kind == SchemaImportChangeKind.Removed && c.Mine != null && c.Incoming == null);
        row.Changes.Single(c => c.Field == "field:added").Should().Match<SchemaImportChange>(c => c.Kind == SchemaImportChangeKind.Added && c.Mine == null && c.Incoming != null);
        row.Changes.Single(c => c.Field == "field:email.type").Should().BeEquivalentTo(new { Kind = SchemaImportChangeKind.Changed, Mine = "String", Incoming = "Int" });
    }

    // ── Policies (H4, example 1) ──

    [Fact]
    public async Task Analyze_TargetOnlyPolicy_IsRemoved_WithMineAndNoIncoming_H4_Example1()
    {
        GivenFullOrder();
        var doc = ExportDocs(SchemaExportOption.All).Single();
        doc.RowLevelPolicies.RemoveAll(p => p.PolicyName == "p1");

        var row = (await AnalyzeAsync(V2(SchemaExportOption.All, doc))).Rows.Single();

        row.Status.Should().Be(SchemaImportStatus.Changed);
        var change = row.Changes.Should().ContainSingle().Subject;
        change.Field.Should().Be($"policy:rls:p1:{PolicyOperation.READ}");
        change.Kind.Should().Be(SchemaImportChangeKind.Removed);
        change.Mine.Should().NotBeNullOrEmpty();
        JsonNode.Parse(change.Mine!)!["ruleGroup"].Should().NotBeNull();
        change.Incoming.Should().BeNull();
    }

    [Fact]
    public async Task Analyze_Policies_MatchedByNameAndOperation_PerType_H4()
    {
        GivenFullOrder();
        var doc = ExportDocs(SchemaExportOption.All).Single();
        doc.RowLevelPolicies.Single(p => p.PolicyName == "p1").Priority = 9;                      // changed
        doc.RowLevelPolicies.Single(p => p.PolicyName == "p2").Operation = PolicyOperation.DELETE;  // other key: removed + added
        doc.RowLevelPolicies.Add(new ExportAccessPolicy { PolicyName = "p3", PolicyType = PolicyType.RLS, Operation = PolicyOperation.READ, RuleGroup = Plain(), IsAllowPolicy = true });
        // The CLS policy now covers email too: its compared value includes the field set.
        doc.Fields.Single(f => f.Name == "email").AccessPolicies = [.. doc.Fields.Single(f => f.Name == "name").AccessPolicies!];

        var row = (await AnalyzeAsync(V2(SchemaExportOption.All, doc))).Rows.Single();

        row.Changes.Select(c => (c.Field, c.Kind)).Should().BeEquivalentTo(new[]
        {
            ("policy:rls:p1:READ", SchemaImportChangeKind.Changed),
            ("policy:rls:p2:EDIT", SchemaImportChangeKind.Removed),
            ("policy:rls:p2:DELETE", SchemaImportChangeKind.Added),
            ("policy:rls:p3:READ", SchemaImportChangeKind.Added),
            ("policy:cls:c1:READ", SchemaImportChangeKind.Changed),
        });
        var changed = row.Changes.Single(c => c.Field == "policy:rls:p1:READ");
        JsonNode.Parse(changed.Mine!)!["priority"]!.GetValue<int>().Should().Be(1);
        JsonNode.Parse(changed.Incoming!)!["priority"]!.GetValue<int>().Should().Be(9);
        var cls = row.Changes.Single(c => c.Field == "policy:cls:c1:READ");
        JsonNode.Parse(cls.Incoming!)!["fieldNames"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("email", "name");
    }

    [Fact]
    public async Task Analyze_DuplicatePolicyKeyOnOneSide_IsRemovedPlusAdded_D16()
    {
        GivenFullOrder();
        StorePolicy("p1", PolicyOperation.READ, priority: 2);   // p1/READ twice in the target
        var doc = ExportDocs(SchemaExportOption.All).Single();
        doc.RowLevelPolicies.RemoveAll(p => p.PolicyName == "p1" && p.Priority == 2);

        var row = (await AnalyzeAsync(V2(SchemaExportOption.All, doc))).Rows.Single();

        row.Changes.Where(c => c.Field == "policy:rls:p1:READ").Select(c => c.Kind)
            .Should().BeEquivalentTo([SchemaImportChangeKind.Removed, SchemaImportChangeKind.Removed, SchemaImportChangeKind.Added]);
        row.Changes.Should().HaveCount(3);
    }

    // ── Validation rules (H5, H14) ──

    [Fact]
    public async Task Analyze_ValidationRules_ByFieldAndType_OneChangePerProperty_H5()
    {
        GivenFullOrder();
        StoreRules("o1", "email", Rule(ValidationType.MaxLength, 50));
        var doc = ExportDocs(SchemaExportOption.All).Single();
        var regex = doc.Fields.Single(f => f.Name == "name").ValidationRules!.Single(r => r.Type == ValidationType.Regex);
        regex.Value = "^b";
        regex.ErrorMessage = "starts with b";
        doc.Fields.Single(f => f.Name == "email").ValidationRules = [new ExportValidationRule { Type = ValidationType.NotEmpty, IsActive = true }];

        var row = (await AnalyzeAsync(V2(SchemaExportOption.All, doc))).Rows.Single();

        row.Changes.Select(c => (c.Field, c.Kind)).Should().BeEquivalentTo(new[]
        {
            ("validation:name:Regex.value", SchemaImportChangeKind.Changed),
            ("validation:name:Regex.errorMessage", SchemaImportChangeKind.Changed),
            ("validation:email:MaxLength", SchemaImportChangeKind.Removed),
            ("validation:email:NotEmpty", SchemaImportChangeKind.Added),
        });
        row.Changes.Single(c => c.Field == "validation:name:Regex.value").Should().BeEquivalentTo(new { Mine = "^a", Incoming = "^b" });
        row.Changes.Single(c => c.Field == "validation:email:MaxLength").Incoming.Should().BeNull();
        row.Changes.Single(c => c.Field == "validation:email:NotEmpty").Mine.Should().BeNull();
    }

    [Fact]
    public async Task Analyze_DuplicateRuleKeyOnOneSide_IsRemovedPlusAdded_D16()
    {
        StoreEntity("Order", "o1", Field("name"));
        StoreRules("o1", "name", Rule(ValidationType.Regex, "^a"), Rule(ValidationType.Regex, "^b"));
        var doc = ExportDocs(SchemaExportOption.ValidationRules).Single();
        doc.Fields.Single(f => f.Name == "name").ValidationRules!.RemoveAt(1);

        var row = (await AnalyzeAsync(V2(SchemaExportOption.ValidationRules, doc))).Rows.Single();

        row.Changes.Select(c => (c.Field, c.Kind)).Should().BeEquivalentTo(new[]
        {
            ("validation:name:Regex", SchemaImportChangeKind.Removed),
            ("validation:name:Regex", SchemaImportChangeKind.Removed),
            ("validation:name:Regex", SchemaImportChangeKind.Added),
        });
    }

    [Fact]
    public async Task Analyze_V2WithValidationRules_ListsRulesOfFieldsNotInTheFileAsRemoved_H14()
    {
        StoreEntity("Order", "o1", Field("name"), Field("old"));
        StoreRules("o1", "name", Rule(ValidationType.NotEmpty));
        StoreRules("o1", "old", Rule(ValidationType.NotEmpty));
        var doc = ExportDocs(SchemaExportOption.ValidationRules).Single();
        doc.Fields.RemoveAll(f => f.Name == "old");

        var row = (await AnalyzeAsync(V2(SchemaExportOption.ValidationRules, doc))).Rows.Single();

        Fields(row).Should().BeEquivalentTo("field:old", "validation:old:NotEmpty");
        row.Changes.Single(c => c.Field == "validation:old:NotEmpty").Kind.Should().Be(SchemaImportChangeKind.Removed);
    }

    [Fact]
    public async Task Analyze_LegacyFile_KeepsTodaysRule_NoRemovedRowsForFieldsWithoutRules_H14()
    {
        StoreEntity("Order", "o1", Field("name"), Field("email"));
        StoreRules("o1", "name", Rule(ValidationType.NotEmpty));
        StoreRules("o1", "email", Rule(ValidationType.NotEmpty));
        var docs = ExportDocs(SchemaExportOption.Schema);
        // Only name carries rules in the file (an empty list); email carries none (null).
        docs[0].Fields.Single(f => f.Name == "name").ValidationRules = [];

        var row = (await AnalyzeAsync(Legacy(docs))).Rows.Single();

        Fields(row).Should().Equal("validation:name:NotEmpty");
        row.Changes.Single().Kind.Should().Be(SchemaImportChangeKind.Removed);
    }

    // ── Indexes (H6, example 2, C12) ──

    [Fact]
    public async Task Analyze_SameIndexNameOtherUniqueness_IsRemovedPlusAdded_H6_Example2()
    {
        StoreEntity("Order", "o1", Field("a"));
        StoreIndex("o1", "ix_a", false, ("a", 1));
        var doc = ExportDocs(SchemaExportOption.Indexes).Single();
        doc.Indexes!.Single().IsUnique = true;

        var row = (await AnalyzeAsync(V2(SchemaExportOption.Indexes, doc))).Rows.Single();

        row.Changes.Select(c => (c.Field, c.Kind)).Should().BeEquivalentTo(new[]
        {
            ("index:ix_a", SchemaImportChangeKind.Removed),
            ("index:ix_a", SchemaImportChangeKind.Added),
        });
        row.Changes.Single(c => c.Kind == SchemaImportChangeKind.Removed).Should().Match<SchemaImportChange>(c => c.Mine != null && c.Incoming == null);
        row.Changes.Single(c => c.Kind == SchemaImportChangeKind.Added).Should().Match<SchemaImportChange>(c => c.Mine == null && c.Incoming != null);
        row.IndexesToDrop.Should().ContainSingle().Which.Name.Should().Be("ix_a");
        row.IndexesToCreate.Should().ContainSingle().Which.IsUnique.Should().BeTrue();
        row.UniqueIndexOps.Should().BeEmpty();
    }

    [Fact]
    public async Task Analyze_Indexes_MatchedByFieldsDirectionAndUnique_NotByName_OnlyAddedOrRemoved_H6()
    {
        StoreEntity("Order", "o1", Field("a"), Field("b"));
        StoreIndex("o1", "ix_a", false, ("a", 1));
        StoreIndex("o1", "ix_b", false, ("b", 1));
        var doc = ExportDocs(SchemaExportOption.Indexes).Single();
        doc.Indexes!.Single(i => i.Name == "ix_a").Name = "renamed";       // same keys: same index
        doc.Indexes!.Single(i => i.Name == "ix_b").Fields[0].Direction = -1; // other direction: another index

        var row = (await AnalyzeAsync(V2(SchemaExportOption.Indexes, doc))).Rows.Single();

        row.Changes.Select(c => (c.Field, c.Kind)).Should().BeEquivalentTo(new[]
        {
            ("index:ix_b", SchemaImportChangeKind.Removed),
            ("index:ix_b", SchemaImportChangeKind.Added),
        });
        row.Changes.Should().OnlyContain(c => c.Kind != SchemaImportChangeKind.Changed);
    }

    [Fact]
    public async Task Analyze_IdAnd2dsphereIndexRows_AreNeverListed_C12()
    {
        StoreEntity("Order", "o1", Field("email"), Field("location", "GeoJson"));
        StoreIndex("o1", "_id_", false, ("_id", 1));
        StoreIndex("o1", "location_2dsphere", false, ("location", 1));
        StoreIndex("o1", "email_1", true, ("email", 1));
        var doc = ExportDocs(SchemaExportOption.Indexes).Single();
        doc.Indexes = doc.Indexes!.Where(i => i.Name == "email_1").ToList();

        var row = (await AnalyzeAsync(V2(SchemaExportOption.Indexes, doc))).Rows.Single();

        row.Changes.Should().BeEmpty();
        row.Status.Should().Be(SchemaImportStatus.Same);
        row.CurrentIndexes.Select(i => i.Name).Should().Equal("email_1");
        row.IndexesToDrop.Should().BeEmpty();
    }

    // ── Categories out of scope (H7) and part hashes ──

    [Fact]
    public async Task Analyze_CategoriesNotInTheV2Options_GiveNoChange_AndNullPartHashes_H7()
    {
        GivenFullOrder();
        var doc = ExportDocs(SchemaExportOption.Schema).Single();
        // Whatever the file carries for the other parts is left out (Prepare), and the project's are not compared.
        doc.RowLevelPolicies = [new ExportAccessPolicy { PolicyName = "other", Operation = PolicyOperation.READ, RuleGroup = Plain(), IsAllowPolicy = true }];

        var row = (await AnalyzeAsync(V2(SchemaExportOption.Schema, doc))).Rows.Single();

        row.Changes.Should().BeEmpty();
        row.Status.Should().Be(SchemaImportStatus.Same);
        row.Current.Schema.Should().NotBeNull();
        row.Current.Policies.Should().BeNull();
        row.Current.Validations.Should().BeNull();
        row.Current.Indexes.Should().BeNull();
        row.IncomingParts.Policies.Should().BeNull();
        row.IncomingParts.Validations.Should().BeNull();
        row.IncomingParts.Indexes.Should().BeNull();
        _repo.Verify(r => r.GetItemsAsync<DataAccessPolicy, DataAccessPolicy>(It.IsAny<FilterDefinition<DataAccessPolicy>>(), It.IsAny<SortDefinition<DataAccessPolicy>?>(), It.IsAny<string>()), Times.Never);
        _repo.Verify(r => r.GetItemsAsync<DataValidation, DataValidation>(It.IsAny<FilterDefinition<DataValidation>>(), It.IsAny<SortDefinition<DataValidation>?>(), It.IsAny<string>()), Times.Never);
    }

    // ── Fingerprints (D15) ──

    [Fact]
    public async Task Fingerprint_IsTheHashOfThePartHashes_StableForTheSameState()
    {
        GivenFullOrder();
        var docs = ExportDocs(SchemaExportOption.All);

        var first = (await AnalyzeAsync(V2(SchemaExportOption.All, docs))).Rows.Single();
        var second = (await AnalyzeAsync(V2(SchemaExportOption.All, ExportDocs(SchemaExportOption.All)))).Rows.Single();

        first.CurrentFingerprint.Should().MatchRegex("^[0-9a-f]{64}$");
        second.CurrentFingerprint.Should().Be(first.CurrentFingerprint);
        var canonical = SchemaExchangeCodec.Canonicalize(new JsonObject
        {
            ["schema"] = first.Current.Schema,
            ["policies"] = first.Current.Policies,
            ["validations"] = first.Current.Validations,
            ["indexes"] = first.Current.Indexes,
        });
        first.CurrentFingerprint.Should().Be(Sha256(canonical));
    }

    [Theory]
    [InlineData("schema")]
    [InlineData("policies")]
    [InlineData("validations")]
    [InlineData("indexes")]
    public async Task Fingerprint_ChangesWhenOnePartChanges_D15(string part)
    {
        GivenFullOrder();
        var file = V2(SchemaExportOption.All, ExportDocs(SchemaExportOption.All));
        var before = (await AnalyzeAsync(file)).Rows.Single();

        switch (part)
        {
            case "schema": _schemas.Single().Description = "edited"; break;
            case "policies": _policies[0].Priority = 7; break;
            case "validations": _validations[0].Validations[0].ErrorMessage = "edited"; break;
            case "indexes": StoreIndex("o1", "email_1_name_1", false, ("email", 1), ("name", 1)); break;
        }

        var file2 = V2(SchemaExportOption.All, ExportDocs(SchemaExportOption.All));
        var after = (await AnalyzeAsync(file2)).Rows.Single();

        after.CurrentFingerprint.Should().NotBe(before.CurrentFingerprint);
        var hashes = (SchemaImportPartHashes h) => new Dictionary<string, string?> { ["schema"] = h.Schema, ["policies"] = h.Policies, ["validations"] = h.Validations, ["indexes"] = h.Indexes };
        var changedParts = hashes(before.Current).Where(p => hashes(after.Current)[p.Key] != p.Value).Select(p => p.Key);
        changedParts.Should().Equal(part);
    }

    // ── Requires (H13) and dependencyBlocked (C7) ──

    private static SchemaExportDocument Team() => EntityDoc("Team",
        new ExportFieldDefinition { Name = "MemberUserIds", Type = "String", IsArray = true },
        ExportField("Code"));

    private static SchemaExportDocument Employee(PolicyRuleGroup rules) => new()
    {
        SchemaName = "Employee", CollectionName = "Employees", SchemaType = SchemaType.Entity,
        Fields = [ExportField("UserId"), ExportField("DepartmentId"), ExportField("Name")],
        RowLevelPolicies = [new ExportAccessPolicy { PolicyName = "Same department", PolicyType = PolicyType.RLS, Operation = PolicyOperation.READ, RuleGroup = rules, IsAllowPolicy = true }],
    };

    [Fact]
    public async Task Requires_FromFieldType_ReferenceRule_AndPolicyLookup_H13()
    {
        var byType = EntityDoc("Order", ExportField("team", "Team"));
        var byRule = EntityDoc("Invoice", ExportField("teamCode"));
        byRule.Fields[0].ValidationRules = [new ExportValidationRule { Type = ValidationType.Reference, Value = "Team", SecondaryValue = "Code", IsActive = true }];
        var byNotExistsIn = EntityDoc("Lead", ExportField("teamCode"));
        byNotExistsIn.Fields[0].ValidationRules = [new ExportValidationRule { Type = ValidationType.NotExistsIn, Value = "Team", SecondaryValue = "Code", IsActive = true }];
        var byLookup = Employee(Lookup("DepartmentId", "Team", "ItemId", Where("MemberUserIds", "UserId")));

        var analysis = await AnalyzeAsync(V2(SchemaExportOption.All, byType, byRule, byNotExistsIn, byLookup, Team()));

        analysis.Rows.Should().OnlyContain(r => r.Status == SchemaImportStatus.New, string.Join(" | ", analysis.Rows.SelectMany(r => r.Reasons)));
        analysis.Rows.Take(4).Should().OnlyContain(r => r.Requires.SequenceEqual(new[] { "Team" }));
        analysis.Rows[4].Requires.Should().BeEmpty();
        analysis.ToPreview().Rows[3].Requires.Should().Equal("Team");
        // The lookup target is in the file: the project is not asked for it.
        _schemaReads.Should().NotContain(r => r.Contains("\"Team\"", StringComparison.Ordinal) && r.Contains("\"IsDeleted\" : false", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DependencyBlocked_WhenARequiredSchemaIsBlocked_Transitively_C7()
    {
        var analysis = await AnalyzeAsync(V2(SchemaExportOption.Schema,
            DtoDoc("A", ExportField("b", "B")),
            DtoDoc("B", ExportField("c", "C")),
            DtoDoc("C", ExportField("amount", "Decimal")),
            DtoDoc("D", ExportField("name"))));

        analysis.Rows.Select(r => (r.SchemaName, r.Status, r.ReasonCode)).Should().Equal(
            ("A", SchemaImportStatus.Blocked, SchemaImportReasonCode.DependencyBlocked),
            ("B", SchemaImportStatus.Blocked, SchemaImportReasonCode.DependencyBlocked),
            ("C", SchemaImportStatus.Blocked, SchemaImportReasonCode.Invalid),
            ("D", SchemaImportStatus.New, (string?)null));
        analysis.Rows[0].Requires.Should().Equal("B");
        analysis.Rows[1].Requires.Should().Equal("C");
        analysis.Rows[0].Reasons.Should().Equal("Document[0]: requires 'B', which cannot be imported.");
        analysis.ToPreview().Rows[0].Changes.Should().BeEmpty();
    }

    // ── Reason codes (C6, D30) ──

    [Fact]
    public async Task AmbiguousMatch_BlocksOnlyThatRow_OthersImportable_C6()
    {
        StoreEntity("Order", "o1", Field("email"));
        StoreEntity("Order", "o2", Field("email"));
        StoreEntity("Customer", "c1", Field("name"));
        var docs = ExportDocs(SchemaExportOption.Schema);
        var file = V2(SchemaExportOption.Schema, docs[0], docs[2]);

        var analysis = await AnalyzeAsync(file);

        var order = analysis.Rows[0];
        order.Status.Should().Be(SchemaImportStatus.Blocked);
        order.ReasonCode.Should().Be(SchemaImportReasonCode.AmbiguousMatch);
        order.Reasons.Should().Equal("Document[0]: SchemaName 'Order' matches more than one existing schema; resolve the duplicate before importing.");
        order.Changes.Should().BeEmpty();
        analysis.Rows[1].Status.Should().Be(SchemaImportStatus.Same);
    }

    [Fact]
    public async Task DuplicateInFile_BlocksEveryRowWithTheName()
    {
        var analysis = await AnalyzeAsync(V2(SchemaExportOption.Schema,
            DtoDoc("Order", ExportField("a")), DtoDoc("Order", ExportField("b")), DtoDoc("Customer", ExportField("c"))));

        analysis.Rows.Select(r => (r.Status, r.ReasonCode)).Should().Equal(
            (SchemaImportStatus.Blocked, SchemaImportReasonCode.DuplicateInFile),
            (SchemaImportStatus.Blocked, SchemaImportReasonCode.DuplicateInFile),
            (SchemaImportStatus.New, (string?)null));
        analysis.Rows[1].Reasons.Should().Contain("Document[1]: SchemaName 'Order' is used by more than one document in this import file. Schema names must be unique.");
        analysis.Rows[0].Reasons.Should().Equal("Document[0]: SchemaName 'Order' is used by more than one document in this import file. Schema names must be unique.");
    }

    [Fact]
    public async Task ReservedCollectionName_BlocksTheRow_WithTheValidatorMessage()
    {
        _schemas.Add(new SchemaDefinition { ItemId = "u1", SchemaName = "User", CollectionName = "Users", SchemaType = SchemaType.Entity, IsSystemEntity = true, Fields = [Field("Email")] });
        var doc = EntityDoc("Member", ExportField("email"));
        doc.CollectionName = "Users";

        var analysis = await AnalyzeAsync(V2(SchemaExportOption.Schema, doc, DtoDoc("Other", ExportField("x"))));

        analysis.Rows[0].Status.Should().Be(SchemaImportStatus.Blocked);
        analysis.Rows[0].ReasonCode.Should().Be(SchemaImportReasonCode.ReservedCollectionName);
        analysis.Rows[0].Reasons.Should().Equal("Document[0]: CollectionName 'Users' is reserved by a system entity.");
        analysis.Rows[1].Status.Should().Be(SchemaImportStatus.New);
    }

    [Fact]
    public async Task PlatformCollectionName_BlocksTheRow_AsReserved()
    {
        // KeyValueStores has no system-entity schema document; it is reserved through ReservedCollectionNames.
        var doc = EntityDoc("Settings", ExportField("Key"));
        doc.CollectionName = "KeyValueStores";

        var row = (await AnalyzeAsync(V2(SchemaExportOption.Schema, doc))).Rows.Single();

        row.Status.Should().Be(SchemaImportStatus.Blocked);
        row.ReasonCode.Should().Be(SchemaImportReasonCode.ReservedCollectionName);
        row.Reasons.Should().Equal("Document[0]: CollectionName 'KeyValueStores' is reserved by a system entity.");
    }

    [Fact]
    public async Task CollectionNameConflict_BlocksTheRow_WithTheValidatorMessage()
    {
        StoreEntity("Order", "o1", Field("email"));
        var doc = EntityDoc("Invoice", ExportField("email"));
        doc.CollectionName = "Orders";

        var row = (await AnalyzeAsync(V2(SchemaExportOption.Schema, doc))).Rows.Single();

        row.Status.Should().Be(SchemaImportStatus.Blocked);
        row.ReasonCode.Should().Be(SchemaImportReasonCode.CollectionNameConflict);
        row.Reasons.Should().Equal("Document[0]: CollectionName 'Orders' is already used by schema 'Order'.");
    }

    [Fact]
    public async Task Invalid_BlocksTheRow_WithTheValidatorMessages()
    {
        var analysis = await AnalyzeAsync(V2(SchemaExportOption.Schema, DtoDoc("Order", ExportField("amount", "Decimal")), DtoDoc("Customer", ExportField("name"))));

        var row = analysis.Rows[0];
        row.Status.Should().Be(SchemaImportStatus.Blocked);
        row.ReasonCode.Should().Be(SchemaImportReasonCode.Invalid);
        row.Reasons.Should().ContainSingle().Which.Should().StartWith("Document[0].amount: Type 'Decimal' is not a supported field type. Use 'Float' instead.");
        analysis.Rows[1].Status.Should().Be(SchemaImportStatus.New);
    }

    [Fact]
    public async Task CrossSchemaRuleError_BlocksOnlyItsRow_AsInvalid_C23()
    {
        var employee = Employee(Lookup("DepartmentId", "Nowhere", "ItemId"));

        var analysis = await AnalyzeAsync(V2(SchemaExportOption.All, employee, Team()));

        analysis.Rows[0].Status.Should().Be(SchemaImportStatus.Blocked);
        analysis.Rows[0].ReasonCode.Should().Be(SchemaImportReasonCode.Invalid);
        analysis.Rows[0].Reasons.Should().Equal("Document[0].RowLevelPolicy[Same department]: looks into schema 'Nowhere', which does not exist");
        analysis.Rows[1].Status.Should().Be(SchemaImportStatus.New);
        analysis.Rows[1].Reasons.Should().BeEmpty();
    }

    // ── The IsUniqueData rule without index sync (D19, H12, C16, example 7) ──

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UniqueOnToOff_ListsTheAutoManagedIndexRemoved_AndADrop_NothingElse_H12_C16_Example7(bool legacy)
    {
        StoreEntity("Customer", "c1", Field("email", unique: true), Field("name", required: RequiredOn.Both), Field("location", "GeoJson"));
        StoreIndex("c1", "_id_", false, ("_id", 1));
        StoreIndex("c1", "email_1", true, ("email", 1));
        StoreIndex("c1", "name_1", false, ("name", 1));
        StoreIndex("c1", "location_2dsphere", false, ("location", 1));
        var docs = ExportDocs(SchemaExportOption.Schema);
        docs[0].Fields.Single(f => f.Name == "email").IsUniqueData = false;
        var file = legacy ? Legacy(docs) : V2(SchemaExportOption.Schema, docs);

        var analysis = await AnalyzeAsync(file);

        var row = analysis.Rows.Single();
        row.Status.Should().Be(SchemaImportStatus.Changed);
        // No requiredOn change for legacy (D17) and no index change other than the auto-managed one (D31).
        Fields(row).Should().BeEquivalentTo("field:email.isUniqueData", "index:email_1");
        row.Changes.Single(c => c.Field == "field:email.isUniqueData").Should().BeEquivalentTo(new { Kind = SchemaImportChangeKind.Changed, Mine = "true", Incoming = "false" });
        row.Changes.Single(c => c.Field == "index:email_1").Should().Match<SchemaImportChange>(c => c.Kind == SchemaImportChangeKind.Removed && c.Mine != null && c.Incoming == null);
        row.UniqueIndexOps.Should().ContainSingle().Which.Should().BeEquivalentTo(new UniqueIndexOp { FieldName = "email", Op = UniqueIndexOp.Drop, IndexName = "email_1" });
        analysis.ToPreview().Format.Should().Be(legacy ? "legacy" : "v2");
        analysis.ToPreview().ContentHash.Should().Be(legacy ? null : file.ContentHash);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UniqueOffToOn_ListsTheIndexAdded_AndACreate_H12(bool legacy)
    {
        StoreEntity("Customer", "c1", Field("email"), Field("name"));
        StoreIndex("c1", "name_1", false, ("name", 1));
        var docs = ExportDocs(SchemaExportOption.Schema);
        docs[0].Fields.Single(f => f.Name == "email").IsUniqueData = true;

        var row = (await AnalyzeAsync(legacy ? Legacy(docs) : V2(SchemaExportOption.Schema, docs))).Rows.Single();

        Fields(row).Should().BeEquivalentTo("field:email.isUniqueData", "index:email_1");
        var added = row.Changes.Single(c => c.Field == "index:email_1");
        added.Kind.Should().Be(SchemaImportChangeKind.Added);
        added.Mine.Should().BeNull();
        JsonNode.Parse(added.Incoming!)!["isUnique"]!.GetValue<bool>().Should().BeTrue();
        row.UniqueIndexOps.Should().ContainSingle().Which.Should().BeEquivalentTo(new UniqueIndexOp { FieldName = "email", Op = UniqueIndexOp.Create, IndexName = "email_1" });
    }

    [Fact]
    public async Task NewEntityWithUniqueField_PlansACreate_AndWithIndexesInScopeTheRuleDoesNotApply_D19()
    {
        var withoutIndexes = (await AnalyzeAsync(V2(SchemaExportOption.Schema, EntityDoc("Customer", ExportField("email", unique: true))))).Rows.Single();
        var withIndexes = (await AnalyzeAsync(V2(SchemaExportOption.Indexes, EntityDoc("Customer", ExportField("email", unique: true))))).Rows.Single();

        withoutIndexes.Status.Should().Be(SchemaImportStatus.New);
        withoutIndexes.UniqueIndexOps.Should().ContainSingle().Which.Op.Should().Be(UniqueIndexOp.Create);
        Fields(withoutIndexes).Should().Equal("index:email_1");
        withIndexes.UniqueIndexOps.Should().BeEmpty();
        withIndexes.Changes.Should().BeEmpty();
    }

    // ── Duplicate checks (D26, D32, C15, C20, C21) ──

    private static SchemaExportDocument WithUniqueIndexes(int count)
    {
        var doc = EntityDoc("Customer", Enumerable.Range(1, count).Select(i => ExportField($"f{i}")).ToArray());
        doc.Indexes = Enumerable.Range(1, count)
            .Select(i => new ExportIndexDefinition { Name = $"f{i}_1", IsUnique = true, Fields = [new ExportIndexField { FieldName = $"f{i}", Direction = 1 }] })
            .ToList();
        return doc;
    }

    [Theory]
    [InlineData(DuplicateCheckOutcome.CouldNotCheck, SchemaImportWarningCode.CouldNotCheck)]
    [InlineData(DuplicateCheckOutcome.Duplicates, SchemaImportWarningCode.Duplicates)]
    [InlineData(DuplicateCheckOutcome.NoDuplicates, null)]
    public async Task DuplicateCheck_OutcomeBecomesTheWarning_C15(DuplicateCheckOutcome outcome, string? code)
    {
        _checker.Outcome = outcome;
        var doc = WithUniqueIndexes(1);
        doc.Indexes!.Add(new ExportIndexDefinition { Name = "plain", IsUnique = false, Fields = [new ExportIndexField { FieldName = "f1", Direction = -1 }] });

        var row = (await AnalyzeAsync(V2(SchemaExportOption.Indexes, doc), runDuplicateChecks: true)).Rows.Single();

        // Only the unique index listed as added is checked.
        _checker.Calls.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Collection = "Customers", Fields = new[] { "f1" }, MaxTime = TimeSpan.FromSeconds(5), Database = Tenant });
        if (code is null)
            row.Warnings.Should().BeEmpty();
        else
            row.Warnings.Should().ContainSingle().Which.Should().BeEquivalentTo(new SchemaImportWarning { Index = "f1_1", Code = code });
        row.Status.Should().Be(SchemaImportStatus.New);
    }

    [Fact]
    public async Task DuplicateCheck_RunsForTheD19Create_OnTheSchemasCollection()
    {
        StoreEntity("Customer", "c1", Field("email"));
        var docs = ExportDocs(SchemaExportOption.Schema);
        docs[0].Fields.Single(f => f.Name == "email").IsUniqueData = true;
        _checker.Outcome = DuplicateCheckOutcome.Duplicates;

        var row = (await AnalyzeAsync(Legacy(docs), runDuplicateChecks: true)).Rows.Single();

        _checker.Calls.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Collection = "Customers", Fields = new[] { "email" } });
        row.Warnings.Should().ContainSingle().Which.Should().BeEquivalentTo(new SchemaImportWarning { Index = "email_1", Code = SchemaImportWarningCode.Duplicates });
    }

    [Fact]
    public async Task DuplicateChecks_OverallBudget_SixSlowChecks_FourQueried_SixCouldNotCheck_C20_Example8()
    {
        _checker.Outcome = DuplicateCheckOutcome.CouldNotCheck;
        _checker.Advance = TimeSpan.FromSeconds(5);

        var analysis = await AnalyzeAsync(V2(SchemaExportOption.Indexes, WithUniqueIndexes(6)), runDuplicateChecks: true);

        _checker.Calls.Should().HaveCount(4);
        _checker.Calls.Select(c => c.MaxTime).Should().OnlyContain(t => t == TimeSpan.FromSeconds(5));
        var row = analysis.Rows.Single();
        row.Warnings.Should().HaveCount(6).And.OnlyContain(w => w.Code == SchemaImportWarningCode.CouldNotCheck);
        row.Warnings.Select(w => w.Index).Should().Equal("f1_1", "f2_1", "f3_1", "f4_1", "f5_1", "f6_1");
        row.Changes.Should().HaveCount(6);
    }

    [Fact]
    public async Task DuplicateChecks_MaxTimeIsTheSmallerOfFiveSecondsAndTheRemainingBudget_D32()
    {
        _checker.Outcome = DuplicateCheckOutcome.CouldNotCheck;
        _checker.Advance = TimeSpan.FromSeconds(5);

        var row = (await AnalyzeAsync(V2(SchemaExportOption.Indexes, WithUniqueIndexes(3)), runDuplicateChecks: true, configuration: Config("7"))).Rows.Single();

        _checker.Calls.Select(c => c.MaxTime).Should().Equal(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(2));
        row.Warnings.Should().HaveCount(3).And.OnlyContain(w => w.Code == SchemaImportWarningCode.CouldNotCheck);
    }

    [Theory]
    [InlineData(null, 20)]
    [InlineData("0", 20)]
    [InlineData("-3", 20)]
    [InlineData("7", 7)]
    public void DuplicateCheckBudgetSeconds_MissingOrNotPositive_IsTwenty_D32(string? configured, int expected)
    {
        SchemaImportAnalyzer.DuplicateCheckBudgetSeconds(Config(configured)).Should().Be(expected);
        SchemaImportAnalyzer.DuplicateCheckBudgetKey.Should().Be("DataGateway:SchemaImport:PreviewDuplicateCheckBudgetSeconds");
    }

    [Fact]
    public async Task Analysis_WithoutDuplicateChecks_MakesNoCheckerCall_C21()
    {
        StoreEntity("Customer", "c1", Field("email"));
        var docs = ExportDocs(SchemaExportOption.Schema);
        docs[0].Fields.Single(f => f.Name == "email").IsUniqueData = true;

        var newRow = (await AnalyzeAsync(V2(SchemaExportOption.Indexes, WithUniqueIndexes(3)), runDuplicateChecks: false)).Rows.Single();
        var d19Row = (await AnalyzeAsync(Legacy(docs), runDuplicateChecks: false)).Rows.Single();

        _checker.Calls.Should().BeEmpty();
        newRow.Warnings.Should().BeEmpty();
        d19Row.Warnings.Should().BeEmpty();
        d19Row.UniqueIndexOps.Should().ContainSingle();
        _repo.Verify(r => r.AggregateOneAsync(It.IsAny<string>(), It.IsAny<BsonDocument[]>(), It.IsAny<TimeSpan>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── Reads (§5 budget 2) ──

    [Theory]
    [InlineData(3)]
    [InlineData(6)]
    public async Task Reads_OneQueryPerEntityType_WhateverTheSchemaCount_Budget2(int count)
    {
        for (var i = 0; i < count; i++)
        {
            StoreEntity($"S{i}", $"s{i}", Field("name"));
            StorePolicy("p", PolicyOperation.READ, schemaId: $"s{i}", schemaName: $"S{i}");
            StoreRules($"s{i}", "name", Rule(ValidationType.NotEmpty));
            StoreIndex($"s{i}", "name_1", false, ("name", 1));
        }

        var analysis = await AnalyzeAsync(V2(SchemaExportOption.All, ExportDocs(SchemaExportOption.All)));

        analysis.Rows.Should().HaveCount(count).And.OnlyContain(r => r.Status == SchemaImportStatus.Same);
        _repo.Verify(r => r.GetItemsAsync<DataAccessPolicy, DataAccessPolicy>(It.IsAny<FilterDefinition<DataAccessPolicy>>(), It.IsAny<SortDefinition<DataAccessPolicy>?>(), Tenant), Times.Once);
        _repo.Verify(r => r.GetItemsAsync<DataValidation, DataValidation>(It.IsAny<FilterDefinition<DataValidation>>(), It.IsAny<SortDefinition<DataValidation>?>(), Tenant), Times.Once);
        _repo.Verify(r => r.GetItemsAsync<SchemaIndexDefinition, SchemaIndexDefinition>(It.IsAny<FilterDefinition<SchemaIndexDefinition>>(), It.IsAny<SortDefinition<SchemaIndexDefinition>?>(), Tenant), Times.Once);
        // The analysis' stored-schema read plus the validator's system-entity and collection-name reads.
        _schemaReads.Should().HaveCount(3);
        _repo.Verify(r => r.GetItemsAsync<SchemaDefinition, SchemaDefinition>(It.IsAny<FilterDefinition<SchemaDefinition>>(), It.IsAny<SortDefinition<SchemaDefinition>?>(), It.Is<string>(d => d != Tenant)), Times.Never);
    }

    // ── Compare JSON (#132 §6.1-§6.3) ──

    private static readonly string[] _idOrDateNames = ["ItemId", "itemId", "SchemaId", "schemaId", "CreatedDate", "createdDate", "LastUpdatedDate", "lastUpdatedDate", "CreatedBy", "LastUpdatedBy", "TenantId", "tenantId"];

    private static List<string> Keys(JsonNode? node) => node!.AsObject().Select(p => p.Key).ToList();

    private static SchemaImportPreviewRow PreviewRow(SchemaImportAnalysis analysis, string name) =>
        analysis.ToPreview().Rows.Single(r => r.SchemaName == name);

    [Fact]
    public async Task CompareJson_Example3_SchemaAndValidations_OnlyInScopeParts_NoIdsOrDates_H5()
    {
        StoreEntity("Order", "o1", Field("email"));
        StoreRules("o1", "email", Rule(ValidationType.Regex, "^a", "starts with a"));
        var doc = ExportDocs(SchemaExportOption.Schema | SchemaExportOption.ValidationRules).Single();
        doc.Fields.Single(f => f.Name == "email").ValidationRules!.Single().ErrorMessage = "must start with a";

        var analysis = await AnalyzeAsync(V2(SchemaExportOption.Schema | SchemaExportOption.ValidationRules, doc));

        var row = PreviewRow(analysis, "Order");
        row.Status.Should().Be(SchemaImportStatus.Changed);
        row.CompareJsonOmitted.Should().BeFalse();
        foreach (var side in new[] { row.CurrentJson, row.IncomingJson })
        {
            var json = JsonNode.Parse(side!)!;
            Keys(json).Should().Equal("schema", "validations");
            Keys(json["schema"]).Should().Equal("access", "description", "fields", "schemaType");
            Keys(json).Concat(Keys(json["schema"])).Should().NotContain(_idOrDateNames);
            var rule = json["validations"]!.AsArray().Should().ContainSingle().Subject!;
            rule["key"]!.GetValue<string>().Should().Be("email:Regex");
            Keys(rule["value"]).Should().Equal("errorMessage", "evaluationVersion", "isActive", "secondaryValue", "targetFilter", "value", "when");
            json["schema"]!["fields"]!.AsArray().Should().OnlyContain(f => f!["requiredOn"] != null, "a version 2 file compares RequiredOn");
        }

        JsonNode.Parse(row.CurrentJson!)!["validations"]![0]!["value"]!["errorMessage"]!.GetValue<string>().Should().Be("starts with a");
        JsonNode.Parse(row.IncomingJson!)!["validations"]![0]!["value"]!["errorMessage"]!.GetValue<string>().Should().Be("must start with a");
        // Compact canonical JSON: what the codec writes for the parsed text again.
        row.CurrentJson.Should().Be(SchemaExchangeCodec.Canonicalize(JsonNode.Parse(row.CurrentJson!)));
    }

    [Fact]
    public async Task CompareJson_LegacyFile_LeavesRequiredOnOut()
    {
        StoreEntity("Order", "o1", Field("email", required: RequiredOn.Both));
        var doc = ExportDocs(SchemaExportOption.Schema).Single();
        doc.Description = "Orders";

        var row = PreviewRow(await AnalyzeAsync(Legacy(doc)), "Order");

        row.Status.Should().Be(SchemaImportStatus.Changed);
        foreach (var side in new[] { row.CurrentJson, row.IncomingJson })
        {
            var json = JsonNode.Parse(side!)!;
            Keys(json).Should().Equal("schema");
            json["schema"]!["fields"]!.AsArray().Should().NotBeEmpty().And.OnlyContain(f => !f!.AsObject().ContainsKey("requiredOn"));
        }
    }

    [Theory]
    [InlineData(SchemaExportOption.All, new[] { "indexes", "policies", "schema", "validations" })]
    [InlineData(SchemaExportOption.Schema, new[] { "schema" })]
    [InlineData(SchemaExportOption.Schema | SchemaExportOption.AccessPolicies, new[] { "policies", "schema" })]
    [InlineData(SchemaExportOption.Schema | SchemaExportOption.Indexes, new[] { "indexes", "schema" })]
    public async Task CompareJson_HasOnlyTheInScopeParts_SortedLikeThePartHashes(SchemaExportOption option, string[] keys)
    {
        GivenFullOrder();
        var doc = ExportDocs(option).Single();
        doc.Description = "Orders of customers";

        var row = PreviewRow(await AnalyzeAsync(V2(option, doc)), "Order");

        var current = JsonNode.Parse(row.CurrentJson!)!;
        Keys(current).Should().Equal(keys);
        Keys(JsonNode.Parse(row.IncomingJson!)).Should().Equal(keys);
        if (option.HasFlag(SchemaExportOption.AccessPolicies))
            current["policies"]!.AsArray().Select(p => p!["key"]!.GetValue<string>()).Should()
                .Equal($"cls:c1:{PolicyOperation.READ}", $"rls:p1:{PolicyOperation.READ}", $"rls:p2:{PolicyOperation.EDIT}");
        // The part's items are the same on both sides: only the description changed.
        foreach (var part in keys.Where(k => k != "schema"))
            JsonNode.DeepEquals(current[part], JsonNode.Parse(row.IncomingJson!)![part]).Should().BeTrue(part);
    }

    [Fact]
    public async Task CompareJson_IndexEntries_HaveNoName_AndARenamedIndexIsTheSameOnBothSides()
    {
        StoreEntity("Order", "o1", Field("a"), Field("b"));
        StoreIndex("o1", "ix_a", false, ("a", 1));
        StoreIndex("o1", "ix_ba", true, ("b", -1), ("a", 1));
        var doc = ExportDocs(SchemaExportOption.Schema | SchemaExportOption.Indexes).Single();
        doc.Indexes!.Single(i => i.Name == "ix_a").Name = "renamed";
        doc.Description = "Orders";

        var row = PreviewRow(await AnalyzeAsync(V2(SchemaExportOption.Schema | SchemaExportOption.Indexes, doc)), "Order");

        var current = JsonNode.Parse(row.CurrentJson!)!["indexes"]!;
        var incoming = JsonNode.Parse(row.IncomingJson!)!["indexes"]!;
        JsonNode.DeepEquals(current, incoming).Should().BeTrue();
        current.ToJsonString().Should().Be(
            """[{"fields":[{"direction":1,"fieldName":"a"}],"isUnique":false},{"fields":[{"direction":-1,"fieldName":"b"},{"direction":1,"fieldName":"a"}],"isUnique":true}]""");
        row.IncomingJson.Should().NotContain("renamed").And.NotContain("ix_a");
    }

    [Fact]
    public async Task CompareJson_NewSameBlockedAndDependencyBlockedRows_HaveNone_C1()
    {
        StoreEntity("Tag", "t1", Field("label"));
        // A stored schema the file changes, but which needs a blocked one: analysed as changed, then dependency-blocked.
        _schemas.Add(new SchemaDefinition { ItemId = "a1", SchemaName = "A", SchemaType = SchemaType.Dto, Fields = [Field("x")] });
        var tag = ExportDocs(SchemaExportOption.Schema).Single(d => d.SchemaName == "Tag");

        var analysis = await AnalyzeAsync(V2(SchemaExportOption.Schema,
            tag,
            DtoDoc("A", ExportField("b", "B")),
            DtoDoc("B", ExportField("amount", "Decimal")),
            DtoDoc("Customer", ExportField("name"))));

        analysis.Rows.Select(r => (r.SchemaName, r.Status, r.ReasonCode)).Should().Equal(
            ("Tag", SchemaImportStatus.Same, (string?)null),
            ("A", SchemaImportStatus.Blocked, SchemaImportReasonCode.DependencyBlocked),
            ("B", SchemaImportStatus.Blocked, SchemaImportReasonCode.Invalid),
            ("Customer", SchemaImportStatus.New, (string?)null));
        analysis.Rows[1].Changes.Should().NotBeEmpty("the row was compared before it was blocked");
        analysis.ToPreview(out var summary).Rows.Should().OnlyContain(r => r.CurrentJson == null && r.IncomingJson == null && !r.CompareJsonOmitted);
        summary.Should().Be(new SchemaImportCompareJsonSummary(0, 0, 0));
    }

    [Fact]
    public async Task CompareJson_ASideOverOneMebibyte_IsOmitted_BothNull_C2()
    {
        // The stored side holds a long enum list (the file's description is capped, so the size comes from the project).
        var status = Field("status", "Enum");
        status.EnumValues = Enumerable.Range(0, 80_000).Select(i => $"value_{i:D6}").ToList();
        StoreEntity("Order", "o1", status);
        StoreEntity("Tag", "t1", Field("label"));
        var docs = ExportDocs(SchemaExportOption.Schema);
        docs.Single(d => d.SchemaName == "Order").Fields.Single(f => f.Name == "status").EnumValues = ["draft", "live"];
        docs.Single(d => d.SchemaName == "Tag").Description = "Tags";

        var analysis = await AnalyzeAsync(V2(SchemaExportOption.Schema, docs));

        var preview = analysis.ToPreview(out var summary);
        var order = preview.Rows.Single(r => r.SchemaName == "Order");
        order.Status.Should().Be(SchemaImportStatus.Changed);
        order.Changes.Should().ContainSingle(c => c.Field == "field:status.enumValues");
        order.Should().BeEquivalentTo(new { CurrentJson = (string?)null, IncomingJson = (string?)null, CompareJsonOmitted = true });
        // A later row that fits is still included.
        var tag = preview.Rows.Single(r => r.SchemaName == "Tag");
        tag.CompareJsonOmitted.Should().BeFalse();
        tag.CurrentJson.Should().NotBeNull();
        tag.IncomingJson.Should().NotBeNull();
        summary.Included.Should().Be(1);
        summary.Omitted.Should().Be(1);
        summary.UsedBytes.Should().Be(Encoding.UTF8.GetByteCount(tag.CurrentJson!) + Encoding.UTF8.GetByteCount(tag.IncomingJson!));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(6)]
    public async Task Reads_WithThePreviewsCompareJson_StayOneQueryPerEntityType_C7(int count)
    {
        for (var i = 0; i < count; i++)
        {
            StoreEntity($"S{i}", $"s{i}", Field("name"));
            StorePolicy("p", PolicyOperation.READ, schemaId: $"s{i}", schemaName: $"S{i}");
            StoreRules($"s{i}", "name", Rule(ValidationType.NotEmpty));
            StoreIndex($"s{i}", "name_1", false, ("name", 1));
        }

        var docs = ExportDocs(SchemaExportOption.All);
        docs.ForEach(d => d.Description = "changed");

        var analysis = await AnalyzeAsync(V2(SchemaExportOption.All, docs));
        var preview = analysis.ToPreview();

        preview.Rows.Should().HaveCount(count).And.OnlyContain(r => r.Status == SchemaImportStatus.Changed && r.CurrentJson != null && r.IncomingJson != null);
        _repo.Verify(r => r.GetItemsAsync<DataAccessPolicy, DataAccessPolicy>(It.IsAny<FilterDefinition<DataAccessPolicy>>(), It.IsAny<SortDefinition<DataAccessPolicy>?>(), Tenant), Times.Once);
        _repo.Verify(r => r.GetItemsAsync<DataValidation, DataValidation>(It.IsAny<FilterDefinition<DataValidation>>(), It.IsAny<SortDefinition<DataValidation>?>(), Tenant), Times.Once);
        _repo.Verify(r => r.GetItemsAsync<SchemaIndexDefinition, SchemaIndexDefinition>(It.IsAny<FilterDefinition<SchemaIndexDefinition>>(), It.IsAny<SortDefinition<SchemaIndexDefinition>?>(), Tenant), Times.Once);
        _schemaReads.Should().HaveCount(3);
        _repo.Invocations.Select(i => i.Method.Name).Should().OnlyContain(n => n == nameof(IDbRepository.GetItemsAsync));
    }

    [Fact]
    public async Task CompareJson_LeavesEveryOtherRowPropertyAsBefore_AndTheAnalysisUnchanged_C8()
    {
        GivenFullOrder();
        StoreEntity("Tag", "t1", Field("label"));
        var docs = ExportDocs(SchemaExportOption.All);
        var order = docs.Single(d => d.SchemaName == "Order");
        order.Description = "Orders";
        order.RowLevelPolicies.Single(p => p.PolicyName == "p1").Priority = 7;
        order.Fields.Single(f => f.Name == "email").IsUniqueData = false;
        docs.Add(EntityDoc("Customer", ExportField("name")));

        var analysis = await AnalyzeAsync(V2(SchemaExportOption.All, docs));
        var fingerprints = analysis.Rows.Select(r => r.CurrentFingerprint).ToList();
        var changes = analysis.Rows.Select(r => JsonSerializer.Serialize(r.Changes)).ToList();

        var first = analysis.ToPreview();
        var second = analysis.ToPreview();

        // The rows without the three new properties are exactly the analysis' rows as dev returned them.
        var expected = analysis.Rows.Select(r => new SchemaImportPreviewRow
        {
            SchemaName = r.SchemaName, Status = r.Status, ReasonCode = r.ReasonCode, Reasons = r.Reasons,
            CurrentFingerprint = r.CurrentFingerprint, Requires = r.Requires, Warnings = r.Warnings, Changes = r.IsBlocked ? [] : r.Changes,
        }).ToList();
        foreach (var preview in new[] { first, second })
            preview.Rows.Should().BeEquivalentTo(expected, o => o.WithStrictOrdering()
                .Excluding(r => r.CurrentJson).Excluding(r => r.IncomingJson).Excluding(r => r.CompareJsonOmitted));
        first.Rows.Select(r => r.CurrentJson).Should().Equal(second.Rows.Select(r => r.CurrentJson));
        first.Rows.Select(r => r.IncomingJson).Should().Equal(second.Rows.Select(r => r.IncomingJson));
        first.Rows.Single(r => r.SchemaName == "Order").CurrentJson.Should().NotBeNull();
        // Building the compare JSON changes nothing the apply check or the job reads.
        analysis.Rows.Select(r => r.CurrentFingerprint).Should().Equal(fingerprints);
        analysis.Rows.Select(r => JsonSerializer.Serialize(r.Changes)).Should().Equal(changes);
    }

    // ── The apply check on a subset (§6.3 step 6) ──

    [Fact]
    public async Task ValidateDocuments_OnASubset_ResolvesALeftOutLookupTargetAgainstTheProject()
    {
        var employee = Employee(Lookup("DepartmentId", "Team", "ItemId", Where("MemberUserIds", "UserId")));
        var file = V2(SchemaExportOption.All, employee, Team());
        var analyzer = Analyzer();

        var full = await analyzer.ValidateDocumentsAsync(file.Schemas, Tenant);
        _schemaReads.Should().NotContain(r => r.Contains("\"Team\"", StringComparison.Ordinal) && r.Contains("\"IsDeleted\" : false", StringComparison.Ordinal));

        var subset = await analyzer.ValidateDocumentsAsync([file.Schemas[0]], Tenant);

        full.Should().AllSatisfy(e => e.Should().BeEmpty());
        _schemaReads.Should().Contain(r => r.Contains("\"Team\"", StringComparison.Ordinal) && r.Contains("\"IsDeleted\" : false", StringComparison.Ordinal));
        subset.Should().ContainSingle().Which.Should().Equal("Document[0].RowLevelPolicy[Same department]: looks into schema 'Team', which does not exist");

        // With Team in the project, the subset is valid.
        StoreEntity("Team", "t1", new FieldDefinition { Name = "MemberUserIds", Type = "String", IsArray = true });
        (await analyzer.ValidateDocumentsAsync([file.Schemas[0]], Tenant)).Should().ContainSingle().Which.Should().BeEmpty();
    }

    // ── Fakes ──

    private sealed class FakeClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }

    private sealed record CheckCall(string Collection, IReadOnlyList<string> Fields, TimeSpan MaxTime, string Database);

    /// <summary>A duplicate check that takes <see cref="Advance"/> on the fake clock and returns <see cref="Outcome"/>.</summary>
    private sealed class FakeDuplicateChecker(FakeClock clock) : ISchemaImportDuplicateChecker
    {
        public DuplicateCheckOutcome Outcome { get; set; } = DuplicateCheckOutcome.NoDuplicates;
        public TimeSpan Advance { get; set; }
        public List<CheckCall> Calls { get; } = [];

        public Task<DuplicateCheckOutcome> CheckAsync(string collectionName, IReadOnlyList<string> fieldNames, TimeSpan maxTime, string databaseName, CancellationToken cancellationToken = default)
        {
            Calls.Add(new CheckCall(collectionName, fieldNames.ToList(), maxTime, databaseName));
            clock.Advance(Advance);
            return Task.FromResult(Outcome);
        }
    }
}

/// <summary><see cref="SchemaImportDuplicateChecker"/>: one aggregation per index, any timeout is "could not check" (C15).</summary>
public class SchemaImportDuplicateCheckerTests
{
    private readonly Mock<IDbRepository> _repo = new();

    private Task<DuplicateCheckOutcome> CheckAsync() =>
        new SchemaImportDuplicateChecker(_repo.Object).CheckAsync("Customers", ["email", "name"], TimeSpan.FromSeconds(3), "p");

    [Fact]
    public async Task NoResult_IsNoDuplicates_AndThePipelineGroupsOnTheIndexFields()
    {
        BsonDocument[]? pipeline = null;
        _repo.Setup(r => r.AggregateOneAsync("Customers", It.IsAny<BsonDocument[]>(), TimeSpan.FromSeconds(3), "p", It.IsAny<CancellationToken>()))
            .Callback((string _, BsonDocument[] p, TimeSpan _, string _, CancellationToken _) => pipeline = p)
            .ReturnsAsync((BsonDocument?)null);

        (await CheckAsync()).Should().Be(DuplicateCheckOutcome.NoDuplicates);

        pipeline.Should().Equal(
            new BsonDocument("$group", new BsonDocument { { "_id", new BsonDocument { { "f0", "$email" }, { "f1", "$name" } } }, { "count", new BsonDocument("$sum", 1) } }),
            new BsonDocument("$match", new BsonDocument("count", new BsonDocument("$gt", 1))),
            new BsonDocument("$limit", 1));
    }

    [Fact]
    public async Task AResult_IsDuplicates()
    {
        _repo.Setup(r => r.AggregateOneAsync(It.IsAny<string>(), It.IsAny<BsonDocument[]>(), It.IsAny<TimeSpan>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BsonDocument("count", 2));

        (await CheckAsync()).Should().Be(DuplicateCheckOutcome.Duplicates);
    }

    [Fact]
    public async Task MongoTimeout_IsCouldNotCheck_C15()
    {
        _repo.Setup(r => r.AggregateOneAsync(It.IsAny<string>(), It.IsAny<BsonDocument[]>(), It.IsAny<TimeSpan>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new MongoExecutionTimeoutException(
                new MongoDB.Driver.Core.Connections.ConnectionId(
                    new MongoDB.Driver.Core.Servers.ServerId(new MongoDB.Driver.Core.Clusters.ClusterId(1), new System.Net.DnsEndPoint("localhost", 27017))),
                "operation exceeded time limit"));

        (await CheckAsync()).Should().Be(DuplicateCheckOutcome.CouldNotCheck);
    }

    [Fact]
    public async Task TimeoutException_IsCouldNotCheck_C15()
    {
        _repo.Setup(r => r.AggregateOneAsync(It.IsAny<string>(), It.IsAny<BsonDocument[]>(), It.IsAny<TimeSpan>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException());

        (await CheckAsync()).Should().Be(DuplicateCheckOutcome.CouldNotCheck);
    }
}
