using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Mappers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Models.Export;
using DataGateway.DomainService.Models.Import;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Models.Constants;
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
using SortDirection = DataGateway.DomainService.Models.SortDirection;

namespace DataGateway.DomainService.Tests.Services;

/// <summary>
/// #99: the import review (<see cref="SchemaImportService.PreviewImportAsync"/>) and the apply check
/// (<see cref="SchemaImportService.InitiateImportAsync"/>) with the real <see cref="SchemaImportAnalyzer"/> over a
/// mocked repository holding the project's state, and a mocked file reader.
/// </summary>
[Collection("ContextSerial")]
public sealed class SchemaImportReviewServiceTests : IDisposable
{
    private const string Tenant = "p";
    private const string FileId = "f1";

    private readonly Mock<IMessageClient> _message = new();
    private readonly Mock<IDbRepository> _repo = new();
    private readonly Mock<IServiceScopeFactory> _scopes = new();
    private readonly Mock<ISchemaImportFileReader> _reader = new();
    private readonly Mock<ISchemaImportDuplicateChecker> _checker = new();
    private readonly List<SchemaDefinition> _stored = [];
    private readonly List<DataAccessPolicy> _policies = [];
    private readonly List<DataValidation> _validations = [];
    private readonly List<SchemaIndexDefinition> _indexes = [];
    private readonly List<SchemaImportEvent> _queued = [];

    public SchemaImportReviewServiceTests()
    {
        BlocksTestContext.Set(tenantId: Tenant);
        _repo.Setup(r => r.GetItemsAsync<SchemaDefinition, SchemaDefinition>(It.IsAny<FilterDefinition<SchemaDefinition>>(), It.IsAny<SortDefinition<SchemaDefinition>?>(), It.IsAny<string>()))
            .ReturnsAsync((FilterDefinition<SchemaDefinition> filter, SortDefinition<SchemaDefinition>? _, string _) =>
            {
                // Answered the way MongoDB would for the reads the validator and the analysis make: none of the stored
                // schemas is a system entity, the conflict read ($or) sees all of them, the others match by name.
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
            .ReturnsAsync(() => _indexes.Select(Copy).ToList());
        _message.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<SchemaImportEvent>>()))
            .Callback((ConsumerMessage<SchemaImportEvent> m) => _queued.Add(m.Payload))
            .Returns(Task.CompletedTask);
        _checker.Setup(c => c.CheckAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<TimeSpan>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DuplicateCheckOutcome.NoDuplicates);
    }

    public void Dispose()
    {
        BlocksTestContext.Clear();
        GC.SuppressFinalize(this);
    }

    private SchemaImportService Service(ISchemaImportDuplicateChecker? checker = null)
    {
        var validator = new SchemaImportValidator(_repo.Object);
        var analyzer = new SchemaImportAnalyzer(_repo.Object, validator, checker ?? _checker.Object);
        return new SchemaImportService(_message.Object, _repo.Object, NullLogger<SchemaImportService>.Instance, validator, _scopes.Object, analyzer, _reader.Object);
    }

    /// <summary>The apply service: a strict duplicate checker fails the test on any call (C21).</summary>
    private SchemaImportService ApplyService() => Service(new Mock<ISchemaImportDuplicateChecker>(MockBehavior.Strict).Object);

    private static BsonDocument Render<T>(FilterDefinition<T> filter) =>
        filter.Render(new RenderArgs<T>(BsonSerializer.SerializerRegistry.GetSerializer<T>(), BsonSerializer.SerializerRegistry));

    // Copies, as MongoDB returns them: the analysis changes what it reads.
    private static T Copy<T>(T value) => BsonSerializer.Deserialize<T>(value.ToBsonDocument());

    private void GivenFile(byte[] bytes) => _reader.Setup(r => r.ReadAsync(FileId, It.IsAny<CancellationToken>())).ReturnsAsync(bytes);

    private static byte[] V2(SchemaExportOption option, params SchemaExportDocument[] docs) =>
        SchemaExchangeCodec.Write(docs.ToList(), option, new DateTime(2026, 11, 25, 0, 0, 0, DateTimeKind.Utc));

    private static byte[] Legacy(params SchemaExportDocument[] docs) =>
        System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(docs.ToList());

    private static ExportFieldDefinition Field(string name, bool unique = false, string type = "String", RequiredOn requiredOn = RequiredOn.None) =>
        new() { Name = name, Type = type, IsUniqueData = unique, RequiredOn = requiredOn };

    private static SchemaExportDocument Doc(string name, SchemaType type, params ExportFieldDefinition[] fields) =>
        new() { SchemaName = name, CollectionName = name + "s", SchemaType = type, Fields = fields.ToList() };

    /// <summary>A stored schema exactly as the import would store this document.</summary>
    private SchemaDefinition Store(SchemaExportDocument doc, string id)
    {
        var schema = doc.MapToSchemaDefinition();
        schema.ItemId = id;
        if (schema.SchemaType == SchemaType.Entity)
            schema.AddDefaultFields();
        _stored.Add(schema);
        return schema;
    }

    private static ImportSchemaItem Item(string name, string? fingerprint) => new() { SchemaName = name, ExpectedFingerprint = fingerprint };

    private static ImportSchemaRequest Apply(string? contentHash, params ImportSchemaItem[] items) =>
        new() { FileId = FileId, MessageCoRelationId = "corr-1", ContentHash = contentHash, Items = items.ToList() };

    private async Task<SchemaImportPreview> PreviewAsync()
    {
        var response = await Service().PreviewImportAsync(new SchemaImportPreviewRequest { FileId = FileId });
        response.IsSuccess.Should().BeTrue();
        response.HttpStatusCode.Should().Be(200);
        return response.Data!;
    }

    private static string? Fingerprint(SchemaImportPreview preview, string name) => preview.Rows.Single(r => r.SchemaName == name).CurrentFingerprint;

    private void VerifyNothingQueued()
    {
        _message.Verify(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<SchemaImportEvent>>()), Times.Never);
        _queued.Should().BeEmpty();
    }

    /// <summary>C18: only reads reached the repository; no message, no index service.</summary>
    private void VerifyReadOnly()
    {
        _repo.Invocations.Select(i => i.Method.Name).Should().NotBeEmpty()
            .And.OnlyContain(n => n == nameof(IDbRepository.GetItemsAsync), "the preview writes nothing (no insert, update, upsert, delete, index or aggregation)");
        _message.Invocations.Should().BeEmpty();
        _scopes.Invocations.Should().BeEmpty();
    }

    private static void ShouldBeError<T>(ServiceResponse<T> response, int status, string message)
    {
        response.IsSuccess.Should().BeFalse();
        response.HttpStatusCode.Should().Be(status, "the status is set explicitly, never left at 0");
        response.Message.Should().Be(message);
    }

    // ---------------- Preview ----------------

    [Fact]
    public async Task Preview_EveryStatus_OneRowPerSchemaInFileOrder_AndWritesNothing_H1_H2_H3_C6_C7_C18()
    {
        var same = Doc("Same", SchemaType.Entity, Field("code"));
        Store(same, "s1");
        Store(Doc("Changed", SchemaType.Entity, Field("code")), "c1");
        // Two stored schemas named Dup: that row is ambiguous, the one that needs it is blocked with it.
        Store(Doc("Dup", SchemaType.Dto, Field("street")), "d1");
        Store(Doc("Dup", SchemaType.Dto, Field("street")), "d2");
        var file = V2(SchemaExportOption.All,
            Doc("Tag", SchemaType.Entity, Field("label")),
            same,
            Doc("Changed", SchemaType.Entity, Field("code"), Field("extra")),
            Doc("Dup", SchemaType.Dto, Field("street")),
            Doc("Needs", SchemaType.Entity, Field("address", type: "Dup")));
        GivenFile(file);

        var preview = await PreviewAsync();

        preview.Format.Should().Be("v2");
        preview.ContentHash.Should().Be(SchemaExchangeCodec.Read(file).ContentHash).And.NotBeNullOrEmpty();
        preview.Options.Should().Equal("Schema", "AccessPolicies", "ValidationRules", "Indexes");
        preview.Rows.Select(r => (r.SchemaName, r.Status, r.ReasonCode)).Should().Equal(
            ("Tag", SchemaImportStatus.New, null),
            ("Same", SchemaImportStatus.Same, null),
            ("Changed", SchemaImportStatus.Changed, null),
            ("Dup", SchemaImportStatus.Blocked, SchemaImportReasonCode.AmbiguousMatch),
            ("Needs", SchemaImportStatus.Blocked, SchemaImportReasonCode.DependencyBlocked));

        var tag = preview.Rows[0];
        tag.CurrentFingerprint.Should().BeNull("H2: a new schema has no current state");
        var sameRow = preview.Rows[1];
        sameRow.CurrentFingerprint.Should().MatchRegex("^[0-9a-f]{64}$");
        sameRow.Changes.Should().BeEmpty("H3");
        var changed = preview.Rows[2];
        changed.CurrentFingerprint.Should().MatchRegex("^[0-9a-f]{64}$");
        changed.Changes.Should().ContainSingle(c => c.Field == "field:extra")
            .Which.Should().BeEquivalentTo(new { Kind = SchemaImportChangeKind.Added, Mine = (string?)null });
        preview.Rows[3].Reasons.Should().ContainSingle().Which.Should().Contain("matches more than one existing schema");
        preview.Rows[4].Requires.Should().Equal("Dup");
        preview.Rows[4].Reasons.Should().ContainSingle().Which.Should().Contain("requires 'Dup'");
        preview.Rows.Should().OnlyContain(r => r.Warnings.Count == 0);
        VerifyReadOnly();
    }

    [Fact]
    public async Task Preview_ChangedRow_ReturnsBothCompareJsonSides_OthersNone_AndWritesNothing_H5_C1_C7()
    {
        Store(Doc("Same", SchemaType.Entity, Field("code")), "s1");
        Store(Doc("Changed", SchemaType.Entity, Field("code")), "c1");
        GivenFile(V2(SchemaExportOption.All,
            Doc("Same", SchemaType.Entity, Field("code")),
            Doc("Changed", SchemaType.Entity, Field("code"), Field("extra")),
            Doc("Tag", SchemaType.Entity, Field("label"))));

        var preview = await PreviewAsync();

        var changed = preview.Rows.Single(r => r.SchemaName == "Changed");
        changed.Status.Should().Be(SchemaImportStatus.Changed);
        changed.CompareJsonOmitted.Should().BeFalse();
        var current = System.Text.Json.Nodes.JsonNode.Parse(changed.CurrentJson!)!;
        var incoming = System.Text.Json.Nodes.JsonNode.Parse(changed.IncomingJson!)!;
        current.AsObject().Select(p => p.Key).Should().Equal("indexes", "policies", "schema", "validations");
        current["schema"]!["fields"]!.AsArray().Select(f => f!["name"]!.GetValue<string>()).Should().NotContain("extra");
        incoming["schema"]!["fields"]!.AsArray().Select(f => f!["name"]!.GetValue<string>()).Should().Contain("extra");
        preview.Rows.Where(r => r.SchemaName != "Changed").Should()
            .OnlyContain(r => r.CurrentJson == null && r.IncomingJson == null && !r.CompareJsonOmitted);
        VerifyReadOnly();
    }

    private static readonly System.Text.Json.JsonSerializerOptions _web = new(System.Text.Json.JsonSerializerDefaults.Web);

    [Fact]
    public void PreviewRow_SerializedForTheWeb_CarriesTheCompareJsonFields_C9()
    {
        var row = new SchemaImportPreviewRow { SchemaName = "Order", Status = SchemaImportStatus.Changed, CurrentJson = "{\"schema\":{}}", IncomingJson = "{}", CompareJsonOmitted = false };

        var json = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(row, _web))!;

        json["currentJson"]!.GetValue<string>().Should().Be("{\"schema\":{}}");
        json["incomingJson"]!.GetValue<string>().Should().Be("{}");
        json["compareJsonOmitted"]!.GetValue<bool>().Should().BeFalse();
        var omitted = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(new SchemaImportPreviewRow { CompareJsonOmitted = true }, _web))!;
        omitted["currentJson"].Should().BeNull();
        omitted["incomingJson"].Should().BeNull();
        omitted["compareJsonOmitted"]!.GetValue<bool>().Should().BeTrue();
    }

    [Fact]
    public async Task Preview_InvalidDocument_BlocksOnlyItsRow_AndAZeroSchemaFileGivesNoRows_H1()
    {
        GivenFile(V2(SchemaExportOption.Schema, new SchemaExportDocument { SchemaName = "", Fields = [] }, Doc("Tag", SchemaType.Entity, Field("label"))));

        var preview = await PreviewAsync();

        preview.Rows.Select(r => (r.Status, r.ReasonCode)).Should().Equal(
            (SchemaImportStatus.Blocked, SchemaImportReasonCode.Invalid), (SchemaImportStatus.New, null));
        preview.Rows[0].Reasons.Should().NotBeEmpty().And.OnlyContain(m => m.StartsWith("Document[0]", StringComparison.Ordinal));
        preview.Rows[0].Changes.Should().BeEmpty();

        GivenFile(V2(SchemaExportOption.Schema));
        (await PreviewAsync()).Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task Preview_LegacyFile_FlagTurnedOff_ListsItsAutoManagedIndexRemoved_AndNoRequiredOn_Example7_H12_C16()
    {
        Store(Doc("Customer", SchemaType.Entity, Field("email", unique: true, requiredOn: RequiredOn.Both), Field("name")), "c1");
        _indexes.Add(new SchemaIndexDefinition { ItemId = "i1", SchemaDefinitionItemId = "c1", Name = "email_1", IsUnique = true, Fields = [new IndexFieldSpec { FieldName = "email", Direction = 1 }] });
        _indexes.Add(new SchemaIndexDefinition { ItemId = "i2", SchemaDefinitionItemId = "c1", Name = "email_1_name_1", IsUnique = false, Fields = [new IndexFieldSpec { FieldName = "email", Direction = 1 }, new IndexFieldSpec { FieldName = "name", Direction = 1 }] });
        GivenFile(Legacy(Doc("Customer", SchemaType.Entity, Field("email", requiredOn: RequiredOn.None), Field("name"))));

        var preview = await PreviewAsync();

        preview.Format.Should().Be("legacy");
        preview.ContentHash.Should().BeNull();
        preview.Options.Should().BeNull();
        var row = preview.Rows.Single();
        row.Status.Should().Be(SchemaImportStatus.Changed);
        row.Changes.Select(c => (c.Field, c.Kind)).Should().BeEquivalentTo(new[]
        {
            ("field:email.isUniqueData", SchemaImportChangeKind.Changed),
            ("index:email_1", SchemaImportChangeKind.Removed),
        });
        VerifyReadOnly();
    }

    [Fact]
    public async Task Preview_UniqueIndexAdded_RunsTheDuplicateCheck_AndReportsItsWarning()
    {
        _checker.Setup(c => c.CheckAsync("Customers", It.Is<IReadOnlyList<string>>(f => f.SequenceEqual(new[] { "email" })), It.IsAny<TimeSpan>(), Tenant, It.IsAny<CancellationToken>()))
            .ReturnsAsync(DuplicateCheckOutcome.Duplicates);
        GivenFile(V2(SchemaExportOption.Schema, Doc("Customer", SchemaType.Entity, Field("email", unique: true))));

        var preview = await PreviewAsync();

        preview.Rows.Single().Warnings.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Index = "email_1", Code = SchemaImportWarningCode.Duplicates });
        VerifyReadOnly();
    }

    [Theory]
    [InlineData(SchemaImportErrorCode.FileNotFound, 404)]
    [InlineData(SchemaImportErrorCode.FileTooLarge, 413)]
    public async Task Preview_ReaderRefusesTheFile_ReturnsItsStatus_AndReadsNothingMore_C13(string code, int status)
    {
        _reader.Setup(r => r.ReadAsync(FileId, It.IsAny<CancellationToken>())).ThrowsAsync(new SchemaImportFileException(code, status));

        var response = await Service().PreviewImportAsync(new SchemaImportPreviewRequest { FileId = FileId });

        ShouldBeError(response, status, code);
        response.Data.Should().BeNull();
        _repo.Invocations.Should().BeEmpty();
        _message.Invocations.Should().BeEmpty();
    }

    public static TheoryData<string, string> InvalidFiles => new()
    {
        { "not json", SchemaExchangeCodec.NotAnExportFile },
        { """{"Format":"other","SchemaVersion":2,"Options":["Schema"],"Schemas":[]}""", SchemaExchangeCodec.NotAnExportFile },
        { """{"Format":"blocks.data.schema-export","SchemaVersion":7,"Options":["Schema"],"Schemas":[]}""", SchemaExchangeCodec.UnreadableVersion("7") },
        { """{"Format":"blocks.data.schema-export","SchemaVersion":2,"Options":["Indexes"],"Schemas":[]}""", SchemaExchangeCodec.InvalidOptions },
    };

    [Theory]
    [MemberData(nameof(InvalidFiles))]
    public async Task Preview_UnreadableFile_Returns400InvalidFile_WithThePhase1Message(string content, string message)
    {
        GivenFile(System.Text.Encoding.UTF8.GetBytes(content));

        var response = await Service().PreviewImportAsync(new SchemaImportPreviewRequest { FileId = FileId });

        ShouldBeError(response, 400, SchemaImportErrorCode.InvalidFile);
        response.Errors.Select(e => e.ErrorMessage).Should().Equal(message);
        response.Errors.Should().NotContain(e => e.ErrorMessage.Contains("deserialize", StringComparison.OrdinalIgnoreCase), "the parser's text is not returned");
        _repo.Invocations.Should().BeEmpty();
    }

    /// <summary>An exported v2 file of <c>Order { email }</c> whose field was renamed to <c>mail</c> by hand; its ContentHash is the export's.</summary>
    private static byte[] EditedV2()
    {
        var text = System.Text.Encoding.UTF8.GetString(V2(SchemaExportOption.All, Doc("Order", SchemaType.Entity, Field("email"))));
        return System.Text.Encoding.UTF8.GetBytes(text.Replace("\"email\"", "\"mail\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Preview_V2FileEditedAfterExport_IsReviewedLikeAnyFile_ShowingTheEdit_WithTheRecomputedHash()
    {
        Store(Doc("Order", SchemaType.Entity, Field("email")), "o1");
        var edited = EditedV2();
        GivenFile(edited);

        var preview = await PreviewAsync();

        var row = preview.Rows.Should().ContainSingle().Subject;
        row.Status.Should().Be(SchemaImportStatus.Changed);
        var incoming = System.Text.Json.Nodes.JsonNode.Parse(row.IncomingJson!)!;
        incoming["schema"]!["fields"]!.AsArray().Select(f => f!["name"]!.GetValue<string>()).Should().Contain("mail").And.NotContain("email");
        var root = System.Text.Json.Nodes.JsonNode.Parse(edited)!;
        preview.ContentHash.Should().Be(SchemaExchangeCodec.ContentHash(root["Options"], root["Schemas"]))
            .And.NotBe(root["ContentHash"]!.GetValue<string>(), "the hash is recomputed, not taken from the file");
        VerifyNothingQueued();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Preview_EmptyFileId_Returns400FileIdRequired(string fileId)
    {
        var response = await Service().PreviewImportAsync(new SchemaImportPreviewRequest { FileId = fileId });

        ShouldBeError(response, 400, "File_Id_Is_Required.");
        response.Errors.Should().ContainSingle(e => e.PropertyName == "FileId" && e.ErrorMessage == "File_Id_Is_Required.");
        _reader.Invocations.Should().BeEmpty();
        _repo.Invocations.Should().BeEmpty();
    }

    // ---------------- Apply ----------------

    public static TheoryData<ImportSchemaItem[]?> NoItems => new() { null, Array.Empty<ImportSchemaItem>() };

    [Theory]
    [MemberData(nameof(NoItems))]
    public async Task Apply_WithoutItems_Returns400PreviewRequired_AndQueuesNothing_C1_Example6(ImportSchemaItem[]? items)
    {
        GivenFile(V2(SchemaExportOption.Schema, Doc("Tag", SchemaType.Entity, Field("label"))));

        var response = await ApplyService().InitiateImportAsync(new ImportSchemaRequest { FileId = FileId, Items = items?.ToList() });

        ShouldBeError(response, 400, SchemaImportErrorCode.PreviewRequired);
        VerifyNothingQueued();
        _reader.Invocations.Should().BeEmpty();
        _repo.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task Apply_EmptyFileId_Returns400FileIdRequired()
    {
        var response = await ApplyService().InitiateImportAsync(new ImportSchemaRequest { FileId = "", Items = [Item("Tag", null)] });

        ShouldBeError(response, 400, "File_Id_Is_Required.");
        VerifyNothingQueued();
    }

    [Theory]
    [InlineData(SchemaImportErrorCode.FileNotFound, 404)]
    [InlineData(SchemaImportErrorCode.FileTooLarge, 413)]
    public async Task Apply_ReaderRefusesTheFile_ReturnsItsStatus_C13(string code, int status)
    {
        _reader.Setup(r => r.ReadAsync(FileId, It.IsAny<CancellationToken>())).ThrowsAsync(new SchemaImportFileException(code, status));

        var response = await ApplyService().InitiateImportAsync(Apply(null, Item("Tag", null)));

        ShouldBeError(response, status, code);
        _repo.Invocations.Should().BeEmpty();
        VerifyNothingQueued();
    }

    [Fact]
    public async Task Apply_V2FileEditedAfterExport_WithThePreviewsHash_QueuesTheImport()
    {
        Store(Doc("Order", SchemaType.Entity, Field("email")), "o1");
        GivenFile(EditedV2());
        var preview = await PreviewAsync();
        _repo.Invocations.Clear();

        var response = await ApplyService().InitiateImportAsync(Apply(preview.ContentHash, Item("Order", Fingerprint(preview, "Order"))));

        response.IsSuccess.Should().BeTrue();
        response.HttpStatusCode.Should().Be(200);
        _queued.Should().ContainSingle().Which.ContentHash.Should().Be(preview.ContentHash);
    }

    [Fact]
    public async Task Apply_V2FileEditedAfterExport_WithTheHashTheExportWrote_Returns409FileChanged()
    {
        GivenFile(EditedV2());
        var written = System.Text.Json.Nodes.JsonNode.Parse(EditedV2())!["ContentHash"]!.GetValue<string>();

        var response = await ApplyService().InitiateImportAsync(Apply(written, Item("Order", null)));

        ShouldBeError(response, 409, SchemaImportErrorCode.FileChanged);
        VerifyNothingQueued();
    }

    [Fact]
    public async Task Apply_ContentHashDiffersFromTheFile_Returns409FileChanged_C3()
    {
        var file = V2(SchemaExportOption.Schema, Doc("Tag", SchemaType.Entity, Field("label")));
        GivenFile(file);

        var other = await ApplyService().InitiateImportAsync(Apply(new string('0', 64), Item("Tag", null)));
        var missing = await ApplyService().InitiateImportAsync(Apply(null, Item("Tag", null)));

        ShouldBeError(other, 409, SchemaImportErrorCode.FileChanged);
        ShouldBeError(missing, 409, SchemaImportErrorCode.FileChanged);
        VerifyNothingQueued();
    }

    [Fact]
    public async Task Apply_LegacyFile_RequiresANullContentHash_C3()
    {
        GivenFile(Legacy(Doc("Tag", SchemaType.Entity, Field("label"))));

        var withHash = await ApplyService().InitiateImportAsync(Apply(new string('0', 64), Item("Tag", null)));
        ShouldBeError(withHash, 409, SchemaImportErrorCode.FileChanged);
        VerifyNothingQueued();

        var withNull = await ApplyService().InitiateImportAsync(Apply(null, Item("Tag", null)));
        withNull.IsSuccess.Should().BeTrue();
        _queued.Should().ContainSingle().Which.ContentHash.Should().BeNull();
    }

    [Fact]
    public async Task Apply_UnknownDuplicateAndBlockedItems_Return400SelectionInvalid_WithAnErrorPerItem_C5()
    {
        Store(Doc("Dup", SchemaType.Entity, Field("code")), "d1");
        Store(Doc("Dup", SchemaType.Entity, Field("code")), "d2");
        var file = V2(SchemaExportOption.Schema, Doc("Tag", SchemaType.Entity, Field("label")), Doc("Dup", SchemaType.Entity, Field("code")));
        GivenFile(file);

        var response = await ApplyService().InitiateImportAsync(Apply(SchemaExchangeCodec.Read(file).ContentHash,
            Item("Tag", null), Item("Nope", null), Item("Tag", null), Item("Dup", null)));

        ShouldBeError(response, 400, SchemaImportErrorCode.SelectionInvalid);
        response.Errors.Select(e => (e.PropertyName, e.ErrorMessage)).Should().Equal(
            ("Nope", SchemaImportErrorCode.SchemaNotInFile),
            ("Tag", SchemaImportErrorCode.DuplicateItem),
            ("Dup", SchemaImportErrorCode.BlockedPrefix + SchemaImportReasonCode.AmbiguousMatch));
        VerifyNothingQueued();
    }

    [Fact]
    public async Task Apply_FingerprintTakenBeforeAnEdit_Returns409SchemaChangedAfterPreview_NamingOnlyTheStaleSchemas_C2_Example3()
    {
        var order = Store(Doc("Order", SchemaType.Entity, Field("number")), "o1");
        Store(Doc("Customer", SchemaType.Entity, Field("email")), "c1");
        var file = V2(SchemaExportOption.Schema,
            Doc("Order", SchemaType.Entity, Field("number"), Field("total")),
            Doc("Customer", SchemaType.Entity, Field("email"), Field("name")),
            Doc("Tag", SchemaType.Entity, Field("label")));
        GivenFile(file);
        var preview = await PreviewAsync();

        // Someone edits Order and creates Tag after the review.
        order.Fields.Add(new FieldDefinition { Name = "note", Type = "String" });
        Store(Doc("Tag", SchemaType.Entity, Field("label")), "t1");
        var response = await ApplyService().InitiateImportAsync(Apply(preview.ContentHash,
            Item("Order", Fingerprint(preview, "Order")), Item("Customer", Fingerprint(preview, "Customer")), Item("Tag", null)));

        ShouldBeError(response, 409, SchemaImportErrorCode.SchemaChangedAfterPreview);
        response.Errors.Select(e => (e.PropertyName, e.ErrorMessage)).Should().Equal(
            ("Order", SchemaImportErrorCode.SchemaChangedAfterPreview),
            ("Tag", SchemaImportErrorCode.SchemaChangedAfterPreview));
        VerifyNothingQueued();
    }

    [Fact]
    public async Task Apply_RequiredSchemaNotSelected_Returns400DependencyNotSelected_C5_Example4()
    {
        var file = V2(SchemaExportOption.Schema,
            Doc("Customer", SchemaType.Dto, Field("street")),
            Doc("Order", SchemaType.Entity, Field("number"), Field("customer", type: "Customer")));
        GivenFile(file);
        var preview = await PreviewAsync();
        preview.Rows.Single(r => r.SchemaName == "Order").Requires.Should().Equal("Customer");

        var response = await ApplyService().InitiateImportAsync(Apply(preview.ContentHash, Item("Order", null)));

        ShouldBeError(response, 400, SchemaImportErrorCode.DependencyNotSelected);
        response.Errors.Select(e => (e.PropertyName, e.ErrorMessage)).Should().Equal(("Order", "Customer"));
        VerifyNothingQueued();
    }

    [Fact]
    public async Task Apply_MatchingTheCurrentState_QueuesOneEventWithTheServerComputedItems_AndRunsNoDuplicateCheck_H8_C21()
    {
        // Customer exists with email not unique; the file (no Indexes) turns it on: one planned create.
        Store(Doc("Customer", SchemaType.Entity, Field("email"), Field("name")), "c1");
        var file = V2(SchemaExportOption.Schema,
            Doc("Customer", SchemaType.Entity, Field("email", unique: true), Field("name")),
            Doc("Tag", SchemaType.Entity, Field("label")));
        GivenFile(file);
        var preview = await PreviewAsync();
        _repo.Invocations.Clear();

        var response = await ApplyService().InitiateImportAsync(Apply(preview.ContentHash!.ToUpperInvariant(),
            Item("Tag", null), Item("Customer", Fingerprint(preview, "Customer"))));

        response.IsSuccess.Should().BeTrue();
        response.HttpStatusCode.Should().Be(200);
        response.Data.Should().BeEquivalentTo(new { Acknowledged = true, ItemId = FileId });
        _message.Verify(m => m.SendToConsumerAsync(It.Is<ConsumerMessage<SchemaImportEvent>>(c => c.ConsumerName == GraphQlConstant.DataGatewayQueueName)), Times.Once);
        var queued = _queued.Should().ContainSingle().Subject;
        queued.FileId.Should().Be(FileId);
        queued.ProjectKey.Should().Be(Tenant);
        queued.MessageCoRelationId.Should().Be("corr-1");
        queued.ContentHash.Should().Be(preview.ContentHash);
        queued.Items!.Select(i => i.SchemaName).Should().Equal("Tag", "Customer");

        var tag = queued.Items![0];
        tag.ExpectedFingerprint.Should().BeNull();
        tag.ExpectedParts.Should().BeEquivalentTo(new SchemaImportPartHashes());
        tag.UniqueIndexOps.Should().BeEmpty("a new schema's unique fields: none here");

        var customer = queued.Items![1];
        customer.ExpectedFingerprint.Should().Be(Fingerprint(preview, "Customer")).And.NotBeNull();
        customer.ExpectedParts.Schema.Should().MatchRegex("^[0-9a-f]{64}$");
        customer.ExpectedParts.Policies.Should().BeNull("out of the file's options");
        customer.ExpectedParts.Validations.Should().BeNull();
        customer.ExpectedParts.Indexes.Should().BeNull();
        customer.UniqueIndexOps.Should().ContainSingle().Which.Should().BeEquivalentTo(new UniqueIndexOp { FieldName = "email", Op = UniqueIndexOp.Create, IndexName = "email_1" });

        _repo.Invocations.Select(i => i.Method.Name).Should().OnlyContain(n => n == nameof(IDbRepository.GetItemsAsync), "the apply check writes nothing and runs no aggregation");
    }

    [Fact]
    public async Task Apply_V2WithEveryOption_ForwardsEachPartsHash()
    {
        Store(Doc("Customer", SchemaType.Entity, Field("email")), "c1");
        _policies.Add(new DataAccessPolicy { ItemId = "pol", SchemaId = "c1", SchemaName = "Customer", PolicyName = "p1", PolicyType = PolicyType.RLS, Operation = PolicyOperation.READ, IsAllowPolicy = true });
        var file = V2(SchemaExportOption.All, Doc("Customer", SchemaType.Entity, Field("email")));
        GivenFile(file);
        var preview = await PreviewAsync();

        var response = await ApplyService().InitiateImportAsync(Apply(preview.ContentHash, Item("Customer", Fingerprint(preview, "Customer"))));

        response.IsSuccess.Should().BeTrue();
        var parts = _queued.Single().Items!.Single().ExpectedParts;
        new[] { parts.Schema, parts.Policies, parts.Validations, parts.Indexes }.Should().OnlyContain(h => h != null && h.Length == 64);
    }

    // ---------------- Review fixes: null entries, null items, blank content hash ----------------

    /// <summary>A version 2 file with the given raw Schemas JSON and a matching content hash.</summary>
    private static byte[] RawV2(string schemasJson)
    {
        var options = System.Text.Json.Nodes.JsonNode.Parse("""["Schema","AccessPolicies","ValidationRules","Indexes"]""");
        var schemas = System.Text.Json.Nodes.JsonNode.Parse(schemasJson);
        var root = new System.Text.Json.Nodes.JsonObject
        {
            ["Format"] = SchemaExportFile.FormatName,
            ["SchemaVersion"] = SchemaExportFile.CurrentVersion,
            ["Options"] = options!.DeepClone(),
            ["ContentHash"] = SchemaExchangeCodec.ContentHash(options, schemas),
            ["Schemas"] = schemas!.DeepClone(),
        };
        return System.Text.Encoding.UTF8.GetBytes(root.ToJsonString());
    }

    private const string ValidDoc = """{"SchemaName":"Tag","CollectionName":"Tags","SchemaType":0,"Fields":[{"Name":"label","Type":"String"}]""";

    public static TheoryData<string, bool> NullEntryFiles => new()
    {
        { "[null]", false },
        { "[" + ValidDoc + "}, null]", false },
        { "[" + ValidDoc + ",\"RowLevelPolicies\":[null]}]", false },
        { """[{"SchemaName":"Tag","CollectionName":"Tags","SchemaType":0,"Fields":[null]}]""", false },
        { """[{"SchemaName":"Tag","CollectionName":"Tags","SchemaType":0,"Fields":[{"Name":"label","Type":"String","AccessPolicies":[null]}]}]""", false },
        { """[{"SchemaName":"Tag","CollectionName":"Tags","SchemaType":0,"Fields":[{"Name":"label","Type":"String","ValidationRules":[null]}]}]""", false },
        { "[" + ValidDoc + ",\"Indexes\":[null]}]", true },
        { "[" + ValidDoc + ",\"Indexes\":[{\"Name\":\"ix\",\"Fields\":[null]}]}]", true },
        { "[null]", true },
    };

    [Theory]
    [MemberData(nameof(NullEntryFiles))]
    public async Task PreviewAndApply_FileWithNullEntries_Return400InvalidFile_AndQueueNothing(string schemasJson, bool v2)
    {
        GivenFile(v2 ? RawV2(schemasJson) : System.Text.Encoding.UTF8.GetBytes(schemasJson));

        var preview = await Service().PreviewImportAsync(new SchemaImportPreviewRequest { FileId = FileId });
        var apply = await ApplyService().InitiateImportAsync(Apply(null, Item("Tag", null)));

        ShouldBeError(preview, 400, SchemaImportErrorCode.InvalidFile);
        preview.Errors.Select(e => e.ErrorMessage).Should().Equal(SchemaExchangeCodec.NotAnExportFile);
        ShouldBeError(apply, 400, SchemaImportErrorCode.InvalidFile);
        _repo.Invocations.Should().BeEmpty();
        VerifyNothingQueued();
    }

    [Fact]
    public async Task Preview_DocumentWithNullFields_IsABlockedInvalidRow_AndTheOthersStayImportable()
    {
        var broken = Doc("Broken", SchemaType.Entity);
        broken.Fields = null!;
        GivenFile(Legacy(broken, Doc("Tag", SchemaType.Entity, Field("label"))));

        var preview = await PreviewAsync();

        preview.Rows.Select(r => (r.SchemaName, r.Status, r.ReasonCode)).Should().Equal(
            ("Broken", SchemaImportStatus.Blocked, SchemaImportReasonCode.Invalid),
            ("Tag", SchemaImportStatus.New, null));
        preview.Rows[0].Reasons.Should().NotBeEmpty().And.OnlyContain(m => m.StartsWith("Document[0]", StringComparison.Ordinal));
        VerifyReadOnly();
    }

    [Fact]
    public async Task Apply_NullItem_Returns400SelectionInvalid_AndQueuesNothing_C5()
    {
        GivenFile(Legacy(Doc("Tag", SchemaType.Entity, Field("label"))));

        var response = await ApplyService().InitiateImportAsync(new ImportSchemaRequest { FileId = FileId, Items = [null!, Item("Tag", null)] });

        ShouldBeError(response, 400, SchemaImportErrorCode.SelectionInvalid);
        response.Errors.Select(e => (e.PropertyName, e.ErrorMessage)).Should().Equal((string.Empty, SchemaImportErrorCode.SchemaNotInFile));
        VerifyNothingQueued();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Apply_BlankContentHash_CountsAsNull_LegacyAccepted_V2Refused_C3(string blank)
    {
        GivenFile(V2(SchemaExportOption.Schema, Doc("Tag", SchemaType.Entity, Field("label"))));
        var v2 = await ApplyService().InitiateImportAsync(Apply(blank, Item("Tag", null)));
        ShouldBeError(v2, 409, SchemaImportErrorCode.FileChanged);
        VerifyNothingQueued();

        GivenFile(Legacy(Doc("Tag", SchemaType.Entity, Field("label"))));
        var legacy = await ApplyService().InitiateImportAsync(Apply(blank, Item("Tag", null)));

        legacy.IsSuccess.Should().BeTrue();
        legacy.HttpStatusCode.Should().Be(200);
        _queued.Should().ContainSingle().Which.ContentHash.Should().BeNull();
    }
}

/// <summary>
/// #99 §12: preview → apply → job (<see cref="SchemaImportService.ImportAsync"/> with Items) against a real MongoDB,
/// with the real index and change-log services in the import's own scope: what the review lists removed is really
/// deleted or dropped, and nothing else.
/// </summary>
[Collection("Mongo")]
public sealed class SchemaImportReviewMongoTests : IDisposable
{
    private const string Source = "source";
    private const string Tenant = "tenant";
    private const string FileId = "f";

    private readonly DbRepository _repository;
    private readonly IServiceScopeFactory _scopes;
    private readonly Mock<IMessageClient> _message = new();
    private readonly List<SchemaImportEvent> _queued = [];

    public SchemaImportReviewMongoTests(MongoFixture fixture)
    {
        var source = fixture.CreateDatabase();
        var tenant = fixture.CreateDatabase();
        var contextProvider = new Mock<IDbContextProvider>();
        contextProvider.Setup(p => p.GetDatabase(Source)).Returns(source);
        contextProvider.Setup(p => p.GetDatabase(Tenant)).Returns(tenant);
        contextProvider.Setup(p => p.GetDatabase()).Returns(fixture.CreateDatabase());
        _repository = new DbRepository(contextProvider.Object, Mock.Of<IBlocksSecret>());

        var services = new ServiceCollection();
        services.AddSingleton<IDbRepository>(_repository);
        services.AddSingleton<FluentValidation.IValidator<CreateSchemaIndexRequest>, CreateSchemaIndexRequestValidator>();
        services.AddScoped<IRequestValidator, RequestValidator>();
        services.AddScoped<ISchemaChangeLogService>(_ => new SchemaChangeLogService(_repository, NullLogger<SchemaChangeLogService>.Instance, Mock.Of<DataGateway.DomainService.Notifications.ISchemaChangeNotifier>()));
        services.AddScoped<ISchemaIndexService, SchemaIndexService>();
        _scopes = services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();

        _message.Setup(m => m.SendToConsumerAsync(It.IsAny<ConsumerMessage<SchemaImportEvent>>()))
            .Callback((ConsumerMessage<SchemaImportEvent> m) => _queued.Add(m.Payload))
            .Returns(Task.CompletedTask);
        BlocksTestContext.Set(tenantId: Tenant);
    }

    public void Dispose()
    {
        BlocksTestContext.Clear();
        GC.SuppressFinalize(this);
    }

    private SchemaImportService Service(byte[] file)
    {
        var reader = new Mock<ISchemaImportFileReader>();
        reader.Setup(r => r.ReadAsync(FileId, It.IsAny<CancellationToken>())).ReturnsAsync(file);
        var validator = new SchemaImportValidator(_repository);
        return new SchemaImportService(_message.Object, _repository, NullLogger<SchemaImportService>.Instance, validator, _scopes,
            new SchemaImportAnalyzer(_repository, validator), reader.Object);
    }

    private async Task<SchemaImportPreview> PreviewAsync(byte[] file)
    {
        var response = await Service(file).PreviewImportAsync(new SchemaImportPreviewRequest { FileId = FileId });
        response.HttpStatusCode.Should().Be(200);
        return response.Data!;
    }

    /// <summary>Applies every previewed row with its fingerprint, then runs the job on the queued event.</summary>
    private async Task<SchemaImportResult> ApplyAndRunAsync(byte[] file, SchemaImportPreview preview)
    {
        var service = Service(file);
        var response = await service.InitiateImportAsync(new ImportSchemaRequest
        {
            FileId = FileId,
            ContentHash = preview.ContentHash,
            Items = preview.Rows.Select(r => new ImportSchemaItem { SchemaName = r.SchemaName, ExpectedFingerprint = r.CurrentFingerprint }).ToList(),
        });
        response.HttpStatusCode.Should().Be(200, "apply: {0}", response.Message);
        var queued = _queued[^1];
        queued.Items.Should().NotBeNull();
        return await service.ImportAsync(queued, file);
    }

    private static byte[] V2(SchemaExportOption option, params SchemaExportDocument[] docs) =>
        SchemaExchangeCodec.Write(docs.ToList(), option, new DateTime(2026, 11, 25, 0, 0, 0, DateTimeKind.Utc));

    private static ExportFieldDefinition Field(string name, bool unique = false, string? description = null) =>
        new() { Name = name, Type = "String", IsUniqueData = unique, Description = description ?? string.Empty };

    private static SchemaExportDocument Doc(string name, SchemaType type, params ExportFieldDefinition[] fields) =>
        new() { SchemaName = name, CollectionName = name + "s", SchemaType = type, Fields = fields.ToList() };

    private static ExportAccessPolicy Rls(string name, int priority = 0) =>
        new() { PolicyName = name, PolicyType = PolicyType.RLS, Operation = PolicyOperation.READ, Priority = priority, IsAllowPolicy = true };

    private static ExportValidationRule NotEmpty(string message) =>
        new() { Type = ValidationType.NotEmpty, IsActive = true, ErrorMessage = message };

    /// <summary>Stores the document in the database as the import would (schema, policies, rules); returns the schema id.</summary>
    private async Task<string> StoreAsync(SchemaExportDocument doc, string database, string id)
    {
        var schema = doc.MapToSchemaDefinition();
        schema.ItemId = id;
        if (schema.SchemaType == SchemaType.Entity)
            schema.AddDefaultFields();
        await _repository.InsertManyAsync(new List<SchemaDefinition> { schema }, database);

        var policies = doc.RowLevelPolicies.Select(p => p.MapToRlsPolicy(id, doc.SchemaName)).Concat(doc.MapToClsPolicies(id, doc.SchemaName)).ToList();
        policies.ForEach(p => p.InjectDefaultValue());
        if (policies.Count > 0)
            await _repository.InsertManyAsync(policies, database);

        var validations = doc.Fields.Where(f => f.ValidationRules is { Count: > 0 })
            .Select(f => new DataValidation { SchemaId = id, FieldName = f.Name, Validations = f.ValidationRules!.Select(r => r.MapToValidationRule()).ToList() })
            .ToList();
        validations.ForEach(v => v.InjectDefaultValue());
        if (validations.Count > 0)
            await _repository.InsertManyAsync(validations, database);
        return id;
    }

    private async Task CreateIndexAsync(string schemaId, string database, string? name, bool unique, params (string Field, SortDirection Direction)[] fields)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var created = await scope.ServiceProvider.GetRequiredService<ISchemaIndexService>().CreateIndexAsync(new CreateSchemaIndexRequest
        {
            SchemaDefinitionItemId = schemaId, Name = name, IsUnique = unique,
            Fields = fields.Select(f => new IndexFieldRequest { FieldName = f.Field, Direction = f.Direction }).ToList(),
        }, database, notify: false);
        created.IsSuccess.Should().BeTrue(created.Message);
    }

    /// <summary>The target's index rows as "name unique field:dir,…", ordered by name.</summary>
    private async Task<List<string>> IndexRowsAsync() =>
        (await _repository.GetItemsAsync<SchemaIndexDefinition, SchemaIndexDefinition>(Builders<SchemaIndexDefinition>.Filter.Empty, databaseName: Tenant))
            .Select(i => $"{i.Name} {(i.IsUnique ? "unique" : "plain")} {string.Join(",", i.Fields.Select(f => $"{f.FieldName}:{f.Direction}"))}")
            .OrderBy(n => n, StringComparer.Ordinal).ToList();

    private async Task<List<string>> MongoIndexesAsync(string collection) =>
        (await _repository.ListIndexNamesAsync(collection, Tenant)).OrderBy(n => n, StringComparer.Ordinal).ToList();

    private async Task<List<DataAccessPolicy>> PoliciesAsync() =>
        await _repository.GetItemsAsync<DataAccessPolicy, DataAccessPolicy>(Builders<DataAccessPolicy>.Filter.Empty, databaseName: Tenant);

    private async Task<List<DataValidation>> ValidationsAsync() =>
        await _repository.GetItemsAsync<DataValidation, DataValidation>(Builders<DataValidation>.Filter.Empty, databaseName: Tenant);

    private async Task<System.Text.Json.Nodes.JsonObject> ExportAsync(string project, SchemaExportOption option)
    {
        var (bytes, _) = await new SchemaExportService(Mock.Of<IMessageClient>(), _repository, NullLogger<SchemaExportService>.Instance)
            .BuildExportBytesAsync(new SchemaExportEvent { FileId = "x", ProjectKey = project, ExportOption = option });
        return System.Text.Json.Nodes.JsonNode.Parse(bytes)!.AsObject();
    }

    [Fact]
    public async Task ExportImportRoundTrip_WithIndexes_ThroughTheReview_GivesTheSameFile_AndThenEveryRowIsSame_H1_H3_H8_H9()
    {
        var customer = Doc("Customer", SchemaType.Entity, Field("email", unique: true), Field("name"), Field("code"));
        customer.RowLevelPolicies = [Rls("Readers")];
        customer.Fields[0].ValidationRules = [NotEmpty("Email is required")];
        var id = await StoreAsync(customer, Source, "src-customer");
        await StoreAsync(Doc("Address", SchemaType.Dto, Field("street")), Source, "src-address");
        await CreateIndexAsync(id, Source, null, true, ("email", SortDirection.ASC));
        await CreateIndexAsync(id, Source, "by_name_code", false, ("name", SortDirection.ASC), ("code", SortDirection.DESC));
        var exported = await ExportAsync(Source, SchemaExportOption.All);
        var file = System.Text.Encoding.UTF8.GetBytes(exported.ToJsonString());

        var preview = await PreviewAsync(file);
        preview.Rows.Select(r => (r.SchemaName, r.Status)).Should().BeEquivalentTo(new[] { ("Address", SchemaImportStatus.New), ("Customer", SchemaImportStatus.New) });
        var result = await ApplyAndRunAsync(file, preview);

        result.Created.Should().BeEquivalentTo("Address", "Customer");
        result.Skipped.Should().BeEmpty();
        result.FailedIndexes.Should().BeEmpty();
        var reExported = await ExportAsync(Tenant, SchemaExportOption.All);
        reExported["Schemas"]!.ToJsonString().Should().Be(exported["Schemas"]!.ToJsonString());
        reExported["ContentHash"]!.GetValue<string>().Should().Be(exported["ContentHash"]!.GetValue<string>());
        (await MongoIndexesAsync("Customers")).Should().Equal("_id_", "by_name_code", "email_1");

        var again = await PreviewAsync(file);
        again.Rows.Should().OnlyContain(r => r.Status == SchemaImportStatus.Same && r.Changes.Count == 0, "H3: the imported project equals the file");
        var redo = await ApplyAndRunAsync(file, again);
        redo.Unchanged.Should().BeEquivalentTo("Address", "Customer");
        redo.ImportedSchemaCount.Should().Be(0);
    }

    [Fact]
    public async Task LegacyFile_ThroughTheReview_CreatesTheSchemaWithItsUniqueIndex_ThenDropsOnlyThatIndexWhenTheFlagGoesOff_H12_C16()
    {
        static byte[] Legacy(bool emailUnique) => System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new List<SchemaExportDocument>
        {
            Doc("Customer", SchemaType.Entity, Field("email", unique: emailUnique), Field("name")),
        });

        var first = Legacy(emailUnique: true);
        var preview = await PreviewAsync(first);
        preview.Format.Should().Be("legacy");
        preview.ContentHash.Should().BeNull();
        preview.Rows.Single().Changes.Should().ContainSingle(c => c.Field == "index:email_1" && c.Kind == SchemaImportChangeKind.Added);
        (await ApplyAndRunAsync(first, preview)).Created.Should().Equal("Customer");
        (await IndexRowsAsync()).Should().Equal("email_1 unique email:1");

        var schemaId = (await _repository.GetItemsAsync<SchemaDefinition, SchemaDefinition>(Builders<SchemaDefinition>.Filter.Eq(s => s.SchemaName, "Customer"), databaseName: Tenant)).Single().ItemId;
        await CreateIndexAsync(schemaId, Tenant, null, false, ("email", SortDirection.ASC), ("name", SortDirection.ASC));
        var second = Legacy(emailUnique: false);
        preview = await PreviewAsync(second);
        preview.Rows.Single().Changes.Where(c => c.Field.StartsWith("index:", StringComparison.Ordinal)).Select(c => (c.Field, c.Kind))
            .Should().Equal(("index:email_1", SchemaImportChangeKind.Removed));
        var result = await ApplyAndRunAsync(second, preview);

        result.Updated.Should().Equal("Customer");
        (await IndexRowsAsync()).Should().Equal("email_1_name_1 plain email:1,name:1");
        (await MongoIndexesAsync("Customers")).Should().Equal("_id_", "email_1_name_1");
    }

    [Fact]
    public async Task PoliciesValidationsAndIndexes_AddedRemovedChanged_AreListed_AndTheJobWritesExactlyThat_H4_H5_H6_H9_H14_Example1_Example2()
    {
        var target = Doc("Order", SchemaType.Entity, Field("a"), Field("b"), Field("c"));
        target.RowLevelPolicies = [Rls("p1"), Rls("p2", priority: 1), Rls("keep")];
        target.Fields[0].ValidationRules = [NotEmpty("a is required")];
        var id = await StoreAsync(target, Tenant, "o1");
        // A rule row of a field no longer in the schema (H14).
        var orphan = new DataValidation { SchemaId = id, FieldName = "gone", Validations = [NotEmpty("gone is required").MapToValidationRule()] };
        orphan.InjectDefaultValue();
        await _repository.InsertManyAsync(new List<DataValidation> { orphan }, Tenant);
        await CreateIndexAsync(id, Tenant, "ix_a", false, ("a", SortDirection.ASC));
        await CreateIndexAsync(id, Tenant, "ix_b", false, ("b", SortDirection.ASC));
        await CreateIndexAsync(id, Tenant, "ix_keep", false, ("c", SortDirection.DESC));
        var policyIds = (await PoliciesAsync()).ToDictionary(p => p.PolicyName, p => p.ItemId);

        var incoming = Doc("Order", SchemaType.Entity, Field("a"), Field("b"), Field("c"));
        incoming.RowLevelPolicies = [Rls("p2", priority: 2), Rls("keep"), Rls("p3")];
        incoming.Fields[0].ValidationRules = [NotEmpty("a must be set")];
        incoming.Fields[1].ValidationRules = [NotEmpty("b is required")];
        incoming.Indexes =
        [
            new ExportIndexDefinition { Name = "ix_a", IsUnique = true, Fields = [new ExportIndexField { FieldName = "a", Direction = 1 }] },
            new ExportIndexDefinition { Name = "ix_b", IsUnique = false, Fields = [new ExportIndexField { FieldName = "c", Direction = 1 }] },
            new ExportIndexDefinition { Name = "ix_keep", IsUnique = false, Fields = [new ExportIndexField { FieldName = "c", Direction = -1 }] },
        ];
        var file = V2(SchemaExportOption.All, incoming);

        var preview = await PreviewAsync(file);

        var row = preview.Rows.Single();
        row.Status.Should().Be(SchemaImportStatus.Changed);
        row.Changes.Select(c => (c.Field, c.Kind)).Should().BeEquivalentTo(new[]
        {
            ("policy:rls:p1:READ", SchemaImportChangeKind.Removed),
            ("policy:rls:p2:READ", SchemaImportChangeKind.Changed),
            ("policy:rls:p3:READ", SchemaImportChangeKind.Added),
            ("validation:a:NotEmpty.errorMessage", SchemaImportChangeKind.Changed),
            ("validation:b:NotEmpty", SchemaImportChangeKind.Added),
            ("validation:gone:NotEmpty", SchemaImportChangeKind.Removed),
            // Example 2: same name and fields, other uniqueness; and the same name on other fields.
            ("index:ix_a", SchemaImportChangeKind.Removed),
            ("index:ix_a", SchemaImportChangeKind.Added),
            ("index:ix_b", SchemaImportChangeKind.Removed),
            ("index:ix_b", SchemaImportChangeKind.Added),
        });
        var p1 = row.Changes.Single(c => c.Field == "policy:rls:p1:READ");
        p1.Mine.Should().NotBeNull();
        p1.Incoming.Should().BeNull();
        var p2 = row.Changes.Single(c => c.Field == "policy:rls:p2:READ");
        p2.Mine.Should().Contain("\"priority\":1");
        p2.Incoming.Should().Contain("\"priority\":2");
        row.Changes.Single(c => c.Field == "validation:a:NotEmpty.errorMessage").Should().BeEquivalentTo(new { Mine = "a is required", Incoming = "a must be set" });

        var result = await ApplyAndRunAsync(file, preview);

        result.Updated.Should().Equal("Order");
        result.FailedIndexes.Should().BeEmpty();
        var policies = await PoliciesAsync();
        policies.Select(p => (p.PolicyName, p.Priority)).Should().BeEquivalentTo(new[] { ("p2", 2), ("keep", 0), ("p3", 0) });
        policies.Single(p => p.PolicyName == "p2").ItemId.Should().Be(policyIds["p2"], "a changed policy is updated in place");
        policies.Single(p => p.PolicyName == "keep").ItemId.Should().Be(policyIds["keep"], "an unchanged policy is untouched");
        var validations = await ValidationsAsync();
        validations.Select(v => (v.FieldName, v.Validations.Single().ErrorMessage)).Should().BeEquivalentTo(new[] { ("a", "a must be set"), ("b", "b is required") });
        (await IndexRowsAsync()).Should().Equal("ix_a unique a:1", "ix_b plain c:1", "ix_keep plain c:-1");
        (await MongoIndexesAsync("Orders")).Should().Equal("_id_", "ix_a", "ix_b", "ix_keep");

        (await PreviewAsync(file)).Rows.Single().Status.Should().Be(SchemaImportStatus.Same);
    }

    public static TheoryData<bool> LegacyOrNoIndexes => new() { true, false };

    [Theory]
    [MemberData(nameof(LegacyOrNoIndexes))]
    public async Task LegacyOrV2WithoutIndexes_DropsNoSyncedIndex_C16_C17(bool legacy)
    {
        var target = Doc("Customer", SchemaType.Entity, Field("email", unique: true), Field("name"), Field("code"));
        var id = await StoreAsync(target, Tenant, "c1");
        await StoreAsync(Doc("Other", SchemaType.Entity, Field("x")), Tenant, "x1");
        await CreateIndexAsync(id, Tenant, null, true, ("email", SortDirection.ASC));
        await CreateIndexAsync(id, Tenant, "by_name", false, ("name", SortDirection.ASC));
        await CreateIndexAsync(id, Tenant, "by_code_name", true, ("code", SortDirection.ASC), ("name", SortDirection.DESC));
        await CreateIndexAsync("x1", Tenant, "x_1", false, ("x", SortDirection.ASC));
        var before = await IndexRowsAsync();
        // The file changes a description only and lists no index at all.
        var incoming = Doc("Customer", SchemaType.Entity, Field("email", unique: true), Field("name", description: "Full name"), Field("code"));
        var file = legacy
            ? System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new List<SchemaExportDocument> { incoming })
            : V2(SchemaExportOption.Schema | SchemaExportOption.AccessPolicies | SchemaExportOption.ValidationRules, incoming);

        var preview = await PreviewAsync(file);
        preview.Rows.Select(r => r.SchemaName).Should().Equal("Customer");
        preview.Rows.Single().Changes.Should().NotContain(c => c.Field.StartsWith("index:", StringComparison.Ordinal));
        var result = await ApplyAndRunAsync(file, preview);

        result.Updated.Should().Equal("Customer");
        (await IndexRowsAsync()).Should().Equal(before);
        (await MongoIndexesAsync("Customers")).Should().Equal("_id_", "by_code_name", "by_name", "email_1");
    }

    [Fact]
    public async Task V2WithThePoliciesOption_AndNoPoliciesInTheSource_DeletesTheTargetsPolicies_D13()
    {
        var target = Doc("Customer", SchemaType.Entity, Field("email"));
        target.RowLevelPolicies = [Rls("Readers")];
        target.Fields[0].AccessPolicies = [new ExportAccessPolicy { PolicyName = "Hide", PolicyType = PolicyType.CLS, Operation = PolicyOperation.READ }];
        await StoreAsync(target, Tenant, "c1");
        // A policy named for the schema with no schema id is the schema's too (the import's delete filter).
        var loose = new DataAccessPolicy { SchemaName = "Customer", SchemaId = null, PolicyName = "Loose", PolicyType = PolicyType.RLS, Operation = PolicyOperation.READ };
        loose.InjectDefaultValue();
        await _repository.InsertManyAsync(new List<DataAccessPolicy> { loose }, Tenant);
        var file = V2(SchemaExportOption.AccessPolicies, Doc("Customer", SchemaType.Entity, Field("email")));

        var preview = await PreviewAsync(file);
        preview.Rows.Single().Changes.Select(c => (c.Field, c.Kind)).Should().BeEquivalentTo(new[]
        {
            ("policy:rls:Readers:READ", SchemaImportChangeKind.Removed),
            ("policy:cls:Hide:READ", SchemaImportChangeKind.Removed),
            ("policy:rls:Loose:READ", SchemaImportChangeKind.Removed),
        });
        var result = await ApplyAndRunAsync(file, preview);

        result.Updated.Should().Equal("Customer");
        (await PoliciesAsync()).Should().BeEmpty();
    }

    // ---------------- Review fix: a new schema whose first run crashed after the schema write ----------------

    private static SchemaExportDocument NewCustomer(bool withPolicyAndRule)
    {
        var doc = Doc("Customer", SchemaType.Entity, Field("email", unique: true), Field("name"));
        if (withPolicyAndRule)
        {
            doc.RowLevelPolicies = [Rls("Readers")];
            doc.Fields[1].ValidationRules = [NotEmpty("name is required")];
        }

        return doc;
    }

    /// <summary>Preview and apply (Customer new): the queued event, not yet run.</summary>
    private async Task<(byte[] File, SchemaImportEvent Event)> QueueNewCustomerAsync()
    {
        var file = V2(SchemaExportOption.AccessPolicies | SchemaExportOption.ValidationRules, NewCustomer(withPolicyAndRule: true));
        var preview = await PreviewAsync(file);
        preview.Rows.Single().Status.Should().Be(SchemaImportStatus.New);
        var response = await Service(file).InitiateImportAsync(new ImportSchemaRequest
        {
            FileId = FileId, ContentHash = preview.ContentHash,
            Items = [new ImportSchemaItem { SchemaName = "Customer", ExpectedFingerprint = null }],
        });
        response.HttpStatusCode.Should().Be(200);
        var queued = _queued.Single();
        queued.Items!.Single().UniqueIndexOps.Should().ContainSingle(o => o.Op == UniqueIndexOp.Create && o.FieldName == "email");
        return (file, queued);
    }

    [Fact]
    public async Task NewSchema_FirstRunStoppedAfterTheSchemaWrite_RedeliveryFinishesPoliciesValidationsAndTheUniqueIndex_C10_C22()
    {
        var (file, queued) = await QueueNewCustomerAsync();
        // The first run wrote the schema exactly as the file has it, then stopped.
        await StoreAsync(NewCustomer(withPolicyAndRule: false), Tenant, "c-first-run");

        var result = await Service(file).ImportAsync(queued, file);

        result.Skipped.Should().BeEmpty();
        result.FailedIndexes.Should().BeEmpty();
        result.Created.Concat(result.Updated).Should().Equal("Customer");
        (await PoliciesAsync()).Should().ContainSingle(p => p.PolicyName == "Readers" && p.SchemaId == "c-first-run");
        (await ValidationsAsync()).Should().ContainSingle(v => v.FieldName == "name" && v.SchemaId == "c-first-run");
        (await IndexRowsAsync()).Should().Equal("email_1 unique email:1");
        (await MongoIndexesAsync("Customers")).Should().Equal("_id_", "email_1");

        var again = await Service(file).ImportAsync(queued, file);
        again.Unchanged.Should().Equal("Customer");
        again.ImportedSchemaCount.Should().Be(0);
    }

    [Fact]
    public async Task NewSchema_CreatedMeanwhileBySomeoneElseWithAnotherSchema_IsSkippedChangedAfterPreview_D27()
    {
        var (file, queued) = await QueueNewCustomerAsync();
        await StoreAsync(Doc("Customer", SchemaType.Entity, Field("email"), Field("name"), Field("theirs")), Tenant, "c-other");

        var result = await Service(file).ImportAsync(queued, file);

        result.Skipped.Should().Equal(new SchemaImportSkipped("Customer", SchemaImportResult.ChangedAfterPreview));
        result.ImportedSchemaCount.Should().Be(0);
        (await PoliciesAsync()).Should().BeEmpty();
        (await ValidationsAsync()).Should().BeEmpty();
        (await IndexRowsAsync()).Should().BeEmpty();
        (await _repository.GetItemsAsync<SchemaDefinition, SchemaDefinition>(Builders<SchemaDefinition>.Filter.Empty, databaseName: Tenant))
            .Single().Fields.Should().Contain(f => f.Name == "theirs");
    }
}
