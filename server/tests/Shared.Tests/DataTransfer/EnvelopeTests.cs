using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.Genesis;
using FluentAssertions;
using Moq;
using static Shared.Tests.DataTransfer.DataTransferTestSupport;

namespace Shared.Tests.DataTransfer;

public class EnvelopeTests
{
    private const string _schedule = "blocks.logic.schedule-export";
    private const string _workflow = "blocks.logic.workflow-export";

    private static readonly EnvelopeReadOptions _scheduleV1 = new() { ExpectedFormat = _schedule, CurrentVersion = 1 };

    private static ReadOnlyMemory<byte> Bytes(string json) => Encoding.UTF8.GetBytes(json);

    private static DataTransferException Refused(Action act) =>
        act.Should().Throw<DataTransferException>().Which;

    private static string Items(int count) =>
        "[" + string.Join(",", Enumerable.Range(0, count).Select(i => $"{{\"name\":\"n{i}\"}}")) + "]";

    // ---- Examples 1-5 ----

    [Fact]
    public void Example1_UnwrapV1_IgnoresContentHash()
    {
        var file = """{"format":"blocks.logic.schedule-export","schemaVersion":1,"exportedAt":"2026-12-01T10:00:00Z","source":{"environment":"dev","projectName":"A"},"items":[{"name":"x"}],"secretNames":["k"],"maskedValues":[],"contentHash":"abc"}""";

        var result = Helper().Unwrap(Bytes(file), _scheduleV1);

        result.SchemaVersion.Should().Be(1);
        result.IsLegacy.Should().BeFalse();
        result.Format.Should().Be(_schedule);
        result.Items.Should().ContainSingle().Which.ToJsonString().Should().Be("""{"name":"x"}""");
        result.SecretNames.Should().Equal("k");
        result.Source!.Environment.Should().Be("dev");
        result.Source.ProjectName.Should().Be("A");
        result.ExportedAt.Should().Be(new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc));
        result.ExportedAt!.Value.Kind.Should().Be(DateTimeKind.Utc);
        result.MaskedValues.Should().BeEmpty();
    }

    [Fact]
    public void Example2_WrongFeature_IsWrongFormat()
    {
        var file = $$"""{"format":"{{_schedule}}","schemaVersion":1,"items":[{"name":"x"}]}""";

        var error = Refused(() => Helper().Unwrap(Bytes(file), new EnvelopeReadOptions { ExpectedFormat = _workflow, CurrentVersion = 1 }));

        error.Code.Should().Be("WRONG_FORMAT");
        error.Status.Should().Be(400);
        error.Values.Should().BeEquivalentTo(new Dictionary<string, object?> { ["expected"] = _workflow, ["actual"] = _schedule });
    }

    [Fact]
    public void WrongFormat_CutsActualTo100Characters()
    {
        var longFormat = new string('f', 150);
        var file = $$"""{"format":"{{longFormat}}","schemaVersion":1,"items":[{}]}""";

        var error = Refused(() => Helper().Unwrap(Bytes(file), _scheduleV1));

        ((string)error.Values!["actual"]!).Should().HaveLength(100);
    }

    [Fact]
    public void Example3_NewerVersion_IsUnsupported()
    {
        var file = $$"""{"format":"{{_schedule}}","schemaVersion":2,"items":[{"name":"x"}]}""";

        var error = Refused(() => Helper().Unwrap(Bytes(file), _scheduleV1));

        error.Code.Should().Be("UNSUPPORTED_VERSION");
        error.Status.Should().Be(400);
        error.Values!["version"].Should().Be(2L);
        error.Values["supported"].Should().Be(1);
    }

    [Fact]
    public void Example4_Legacy_ReadAtTheCurrentVersion()
    {
        var file = """{"name":"wf","nodes":[],"edges":[]}""";
        var options = new EnvelopeReadOptions
        {
            ExpectedFormat = _workflow,
            CurrentVersion = 1,
            ReadLegacy = root => [root.AsObject()],
        };

        var result = Helper().Unwrap(Bytes(file), options);

        result.SchemaVersion.Should().Be(0);
        result.IsLegacy.Should().BeTrue();
        result.Format.Should().Be(_workflow);
        result.Items.Should().ContainSingle().Which["name"]!.GetValue<string>().Should().Be("wf");
        result.ExportedAt.Should().BeNull();
        result.Source.Should().BeNull();
        result.SecretNames.Should().BeEmpty();
        result.MaskedValues.Should().BeEmpty();
    }

    [Fact]
    public void Example4_LegacyReturningNoItems_IsNoItems()
    {
        var options = new EnvelopeReadOptions { ExpectedFormat = _workflow, CurrentVersion = 1, ReadLegacy = _ => [] };

        Refused(() => Helper().Unwrap(Bytes("""{"name":"wf"}"""), options)).Code.Should().Be("NO_ITEMS");
    }

    [Fact]
    public void Legacy_ManyItems_AreRead()
    {
        var options = new EnvelopeReadOptions
        {
            ExpectedFormat = _workflow,
            CurrentVersion = 1,
            ReadLegacy = _ => Enumerable.Range(0, 201).Select(_ => new JsonObject()).ToList(),
        };

        Helper().Unwrap(Bytes("""{"name":"wf"}"""), options).Items.Should().HaveCount(201);
    }

    [Fact]
    public void Example4_NoReadLegacy_IsInvalidFile_NeverWrongFormat()
    {
        var error = Refused(() => Helper().Unwrap(Bytes("""{"name":"wf"}"""), _scheduleV1));

        error.Code.Should().Be("INVALID_FILE");
    }

    [Fact]
    public void Legacy_ReadLegacyReturningNull_IsInvalidFile()
    {
        var options = new EnvelopeReadOptions { ExpectedFormat = _workflow, CurrentVersion = 1, ReadLegacy = _ => null };

        Refused(() => Helper().Unwrap(Bytes("""{"name":"wf"}"""), options)).Code.Should().Be("INVALID_FILE");
    }

    [Fact]
    public void Example5_ManyItems_HaveNoLimit()
    {
        var file = $$"""{"format":"{{_schedule}}","schemaVersion":1,"items":{{Items(500)}}}""";

        Helper().Unwrap(Bytes(file), _scheduleV1).Items.Should().HaveCount(500);
    }

    [Fact]
    public void A_file_over_the_area_limit_is_too_large()
    {
        var options = new EnvelopeReadOptions { ExpectedFormat = _schedule, CurrentVersion = 1, MaxFileBytes = 10 };

        var error = Refused(() => Helper().Unwrap(Bytes($$"""{"format":"{{_schedule}}","schemaVersion":1,"items":[{}]}"""), options));

        error.Code.Should().Be("FILE_TOO_LARGE");
        error.Values!["maxBytes"].Should().Be(10L);
    }

    [Fact]
    public void Example5_ExactLimit_IsAccepted_AndOneMoreByte_IsTooLarge()
    {
        const int limit = 1024;
        var helper = Helper(new DataTransferOptions { MaxImportFileBytes = limit });
        var prefix = $$"""{"format":"{{_schedule}}","schemaVersion":1,"items":[{"name":"x"}],"pad":" """;
        var json = prefix + new string('a', limit - Encoding.UTF8.GetByteCount(prefix) - 2) + "\"}";
        Encoding.UTF8.GetByteCount(json).Should().Be(limit);

        helper.Unwrap(Bytes(json), _scheduleV1).Items.Should().HaveCount(1);

        var error = Refused(() => helper.Unwrap(Bytes(json + " "), _scheduleV1));
        error.Code.Should().Be("FILE_TOO_LARGE");
        error.Status.Should().Be(413);
        error.Values!["maxBytes"].Should().Be((long)limit);
        error.Values["actualBytes"].Should().Be((long)limit + 1);
    }

    [Fact]
    public void Size_IsCheckedBeforeParsing()
    {
        var helper = Helper(new DataTransferOptions { MaxImportFileBytes = 4 });

        Refused(() => helper.Unwrap(Bytes("not json"), _scheduleV1)).Code.Should().Be("FILE_TOO_LARGE");
    }

    // ---- C2 ----

    [Theory]
    [InlineData("hello")]
    [InlineData("")]
    [InlineData("[1,2]")]
    [InlineData("\"text\"")]
    [InlineData("""{"format":"blocks.logic.schedule-export","schemaVersion":"1","items":[{}]}""")]
    [InlineData("""{"format":"blocks.logic.schedule-export","schemaVersion":0,"items":[{}]}""")]
    [InlineData("""{"format":"blocks.logic.schedule-export","schemaVersion":1.5,"items":[{}]}""")]
    [InlineData("""{"format":"blocks.logic.schedule-export","items":[{}]}""")]
    [InlineData("""{"format":"blocks.logic.schedule-export","schemaVersion":1}""")]
    [InlineData("""{"format":"blocks.logic.schedule-export","schemaVersion":1,"items":{}}""")]
    public void InvalidFile(string json)
    {
        var error = Refused(() => Helper().Unwrap(Bytes(json), _scheduleV1));

        error.Code.Should().Be("INVALID_FILE");
        error.Status.Should().Be(400);
    }

    [Fact]
    public void ItemNotAnObject_IsInvalidFile_WithItsIndex()
    {
        var file = $$"""{"format":"{{_schedule}}","schemaVersion":1,"items":[{},{},3]}""";

        var error = Refused(() => Helper().Unwrap(Bytes(file), _scheduleV1));

        error.Code.Should().Be("INVALID_FILE");
        error.Values!["index"].Should().Be(2);
    }

    [Fact]
    public void ZeroItems_IsNoItems()
    {
        var file = $$"""{"format":"{{_schedule}}","schemaVersion":1,"items":[]}""";

        Refused(() => Helper().Unwrap(Bytes(file), _scheduleV1)).Code.Should().Be("NO_ITEMS");
    }

    [Fact]
    public void Utf8Bom_IsAccepted()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes($$"""{"format":"{{_schedule}}","schemaVersion":1,"items":[{}]}""")).ToArray();

        Helper().Unwrap(bytes, _scheduleV1).Items.Should().HaveCount(1);
    }

    [Fact]
    public void UnknownProperties_AndHandEdits_AreIgnored()
    {
        var file = $$"""{"format":"{{_schedule}}","schemaVersion":1,"items":[{"name":"x","extra":true}],"contentHash":"bogus","whatever":{"a":1},"secretNames":["a",5,"a"],"maskedValues":[{"itemKey":"0","field":"f","kind":"masked"},{"itemKey":"0","field":"g","kind":"weird"},7]}""";

        var result = Helper().Unwrap(Bytes(file), _scheduleV1);

        result.Items.Should().HaveCount(1);
        result.SecretNames.Should().Equal("a");
        result.MaskedValues.Should().ContainSingle().Which.Field.Should().Be("f");
    }

    [Fact]
    public void UnwrappedItems_AreDetached()
    {
        var file = $$"""{"format":"{{_schedule}}","schemaVersion":1,"items":[{"name":"x"}]}""";

        var item = Helper().Unwrap(Bytes(file), _scheduleV1).Items[0];

        item.Parent.Should().BeNull();
        var act = () => new JsonArray(item);
        act.Should().NotThrow();
    }

    // ---- Wrap, Serialize, round trip ----

    private sealed class Item
    {
        public string Name { get; set; } = string.Empty;

        public string? Note { get; set; }
    }

    private static readonly EnvelopeSource _source = new() { Environment = "dev", ProjectName = "My project" };

    [Fact]
    public void Wrap_StampsUtcNow_AndKeepsEverything()
    {
        var envelope = Helper().Wrap(_workflow, 1, [new Item { Name = "a" }], ["k", "k", "j"],
            [new MaskedValue { ItemKey = "0", Field = "f", Kind = "cleared" }], _source);

        envelope.Format.Should().Be(_workflow);
        envelope.SchemaVersion.Should().Be(1);
        envelope.ExportedAt.Should().Be(Now.UtcDateTime);
        envelope.ExportedAt.Kind.Should().Be(DateTimeKind.Utc);
        envelope.Source.Should().BeSameAs(_source);
        envelope.SecretNames.Should().Equal("k", "j");
        envelope.MaskedValues.Should().ContainSingle();
    }

    [Fact]
    public void Wrap_NoItems_IsExportNoItems()
    {
        Refused(() => Helper().Wrap<Item>(_workflow, 1, [], [], [], _source)).Code.Should().Be("EXPORT_NO_ITEMS");
    }

    [Fact]
    public void Example5_Wrap201_HasNoLimit()
    {
        var items = Enumerable.Range(0, 201).Select(i => new Item { Name = $"n{i}" }).ToList();

        Helper().Wrap(_workflow, 1, items, [], [], _source).Items.Should().HaveCount(201);
    }

    [Fact]
    public void Serialize_UsesTheGivenLimit()
    {
        var envelope = Helper().Wrap(_workflow, 1, [new Item { Name = "n" }], [], [], _source);

        Refused(() => Helper().Serialize(envelope, 10)).Values!["maxBytes"].Should().Be(10L);
    }

    [Fact]
    public void Serialize_WritesTheWireShape_WithItemHashes()
    {
        var helper = Helper();
        var bytes = helper.Serialize(helper.Wrap(_workflow, 1, [new Item { Name = "a" }], ["k"],
            [new MaskedValue { ItemKey = "0", Field = "nodes[2].parameters.headers.Authorization", Kind = "masked" }], _source));
        var text = Encoding.UTF8.GetString(bytes);

        text.Should().Contain("\n"); // indented
        var root = JsonNode.Parse(text)!.AsObject();
        root.Select(p => p.Key).Should().Equal("format", "schemaVersion", "exportedAt", "source", "items", "itemHashes", "secretNames", "maskedValues");
        root["exportedAt"]!.GetValue<string>().Should().Be("2026-12-03T10:00:00.0000000Z");
        root["source"]!.ToJsonString().Should().Be("""{"environment":"dev","projectName":"My project"}""");
        root["items"]![0]!.ToJsonString().Should().Be("""{"name":"a"}"""); // nulls left out
        root["maskedValues"]![0]!["kind"]!.GetValue<string>().Should().Be("masked");
        root["itemHashes"]!.AsArray().Should().ContainSingle().Which!.GetValue<string>().Should().Be(helper.ComputeHash(new Item { Name = "a" }));
        root.ContainsKey("contentHash").Should().BeFalse();
    }

    [Fact]
    public void Serialize_OneAndManyItems_HaveTheSameShape()
    {
        var helper = Helper();
        string Keys(int n) => string.Join(",", JsonNode.Parse(helper.Serialize(helper.Wrap(_workflow, 1,
            Enumerable.Range(0, n).Select(i => new Item { Name = $"n{i}" }).ToList(), [], [], _source)))!.AsObject().Select(p => p.Key));

        Keys(1).Should().Be(Keys(5));
    }

    [Fact]
    public void Serialize_OverTheLimit_IsExportTooLarge()
    {
        var helper = Helper(new DataTransferOptions { MaxImportFileBytes = 100 });
        var envelope = helper.Wrap(_workflow, 1, [new Item { Name = new string('x', 200) }], [], [], _source);

        var error = Refused(() => helper.Serialize(envelope));

        error.Code.Should().Be("EXPORT_TOO_LARGE");
        error.Values!["maxBytes"].Should().Be(100L);
    }

    [Fact]
    public void RoundTrip_ReturnsWhatWasWrapped()
    {
        var helper = Helper();
        var masked = new MaskedValue { ItemKey = "1", Field = "headers.Authorization", Kind = "masked" };
        var bytes = helper.Serialize(helper.Wrap(_schedule, 1, [new Item { Name = "a" }, new Item { Name = "b", Note = "n" }], ["s1", "s2"], [masked], _source));

        var result = helper.Unwrap(bytes, _scheduleV1);

        result.Items.Select(i => i.ToJsonString()).Should().Equal("""{"name":"a"}""", """{"name":"b","note":"n"}""");
        result.SecretNames.Should().Equal("s1", "s2");
        result.MaskedValues.Should().BeEquivalentTo([masked]);
        result.Source.Should().BeEquivalentTo(_source);
        result.ExportedAt.Should().Be(Now.UtcDateTime);
        result.SchemaVersion.Should().Be(1);
    }

    // ---- GetSourceAsync ----

    [Fact]
    public async Task GetSource_ReadsTheCallersTenantAsync()
    {
        var tenants = new Mock<ITenants>();
        tenants.Setup(t => t.GetTenantByID("tenant-1")).Returns(Tenant("tenant-1", "Project One", "stg"));
        BlocksContext.SetContext(BlocksContext.Create(
            tenantId: "tenant-1", roles: ["admin"], userId: "user-1", isAuthenticated: true, requestUri: "/",
            organizationId: "org-1", expireOn: DateTime.UtcNow.AddHours(1), email: string.Empty, permissions: [],
            userName: string.Empty, phoneNumber: string.Empty, displayName: string.Empty, oauthToken: string.Empty,
            originalTenantId: "tenant-1"));
        try
        {
            var source = await Helper(tenants: tenants.Object).GetSourceAsync(CancellationToken.None);

            source.Environment.Should().Be("stg");
            source.ProjectName.Should().Be("Project One");
            source.TenantId.Should().Be("tenant-1");
            source.OrganizationId.Should().Be("org-1");
        }
        finally
        {
            BlocksContext.SetContext(null);
        }
    }

    [Fact]
    public async Task GetSource_UnknownTenant_GivesEmptyStringsAsync()
    {
        BlocksContext.SetContext(null);

        var source = await Helper().GetSourceAsync(CancellationToken.None);

        source.Environment.Should().BeEmpty();
        source.ProjectName.Should().BeEmpty();
        source.TenantId.Should().BeNull();
    }

    [Theory]
    [InlineData("tenant-1", "org-1", true)]
    [InlineData("tenant-1", null, false)]
    [InlineData("tenant-2", "org-1", false)]
    [InlineData(null, null, false)]
    public void IsSamePlace_NeedsTheCallersTenantAndOrganization(string? tenantId, string? organizationId, bool same)
    {
        BlocksContext.SetContext(BlocksContext.Create(
            tenantId: "tenant-1", roles: [], userId: "user-1", isAuthenticated: true, requestUri: "/",
            organizationId: "org-1", expireOn: DateTime.UtcNow.AddHours(1), email: string.Empty, permissions: [],
            userName: string.Empty, phoneNumber: string.Empty, displayName: string.Empty, oauthToken: string.Empty,
            originalTenantId: "tenant-1"));
        try
        {
            Helper().IsSamePlace(new EnvelopeSource { TenantId = tenantId, OrganizationId = organizationId }).Should().Be(same);
            Helper().IsSamePlace(null).Should().BeFalse();
        }
        finally
        {
            BlocksContext.SetContext(null);
        }
    }

    [Fact]
    public void ErrorMessages_HoldOnlyTheCode()
    {
        var file = $$"""{"format":"{{_schedule}}","schemaVersion":1,"items":[{"password":"hunter2"}, 5]}""";

        var error = Refused(() => Helper().Unwrap(Bytes(file), _scheduleV1));

        error.Message.Should().Be("INVALID_FILE");
        JsonSerializer.Serialize(error.Values).Should().NotContain("hunter2");
    }
}
