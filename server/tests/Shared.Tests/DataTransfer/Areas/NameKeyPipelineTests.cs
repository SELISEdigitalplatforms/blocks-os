using System.Text;
using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Blocks.Genesis;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using static Shared.Tests.DataTransfer.Jobs.JobTestSupport;

namespace Shared.Tests.DataTransfer.Areas;

/// <summary>The generic name-key pipeline: review, preview, import job, export job, export start and registration.</summary>
public sealed class NameKeyPipelineTests : IDisposable
{
    private sealed class NameArea : TransferArea
    {
        public override string Area => "names";

        public override string Format => "blocks.names";

        public override int FormatVersion => 1;

        public override TransferKeyKind KeyKind => TransferKeyKind.Name;

        public override IReadOnlyCollection<string> SecretFields => ["secret"];
    }

    /// <summary>Items <c>{ name, value, secret? }</c> kept in a list; <c>fail</c> as a value makes a write throw.</summary>
    private sealed class Names : TransferItems
    {
        public List<TransferExisting> Here { get; } = [];

        public List<string> Writes { get; } = [];

        public override string Area => "names";

        public override IReadOnlyCollection<string> HashIgnore => ["note"];

        public override Task<IReadOnlyList<JsonObject>> ExportAsync(IReadOnlyCollection<string>? ids, CancellationToken ct)
        {
            var missing = ids?.Where(id => Here.All(h => h.Id != id)).ToList() ?? [];
            if (missing.Count > 0) throw NotFound(missing);
            return Task.FromResult<IReadOnlyList<JsonObject>>([.. Here.Where(h => ids is null || ids.Contains(h.Id)).Select(h => (JsonObject)h.Item.DeepClone())]);
        }

        public override string? KeyOf(JsonObject item) => item["name"]?.GetValue<string>();

        public override Task<IReadOnlyList<TransferExisting>> FindAsync(IReadOnlyCollection<string> keys, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<TransferExisting>>([.. Here.Where(h => keys.Contains(h.Key, KeyComparer))]);

        public override Task CheckAsync(IReadOnlyList<TransferItemReview> items, CancellationToken ct)
        {
            foreach (var review in items.Where(r => r.Item["value"]?.GetValue<string>() == "bad")) review.Block(DataTransferCodes.ValidationFailed);
            return Task.CompletedTask;
        }

        public override int OrderOf(JsonObject item) => item["first"] is null ? 1 : 0;

        public Dictionary<string, TransferWrittenByOtherRow> Written { get; } = [];

        public override TransferWrittenByOtherRow? WrittenByOtherRow(string key) => Written.GetValueOrDefault(key);

        public override Task<string> CreateAsync(JsonObject item, CancellationToken ct)
        {
            Write("create", item);
            return Task.FromResult("new-" + KeyOf(item));
        }

        public override Task UpdateAsync(TransferExisting existing, JsonObject item, CancellationToken ct)
        {
            Write("update " + existing.Id, item);
            return Task.CompletedTask;
        }

        private void Write(string what, JsonObject item)
        {
            if (item["value"]?.GetValue<string>() == "fail") throw new InvalidOperationException("boom");
            if (item["value"]?.GetValue<string>() == "missing") throw Missing("module", "m1");
            Writes.Add($"{what} {item.ToJsonString()}");
        }
    }

    private readonly Names _items = new();
    private readonly TransferAreaRegistry _areas = new([new NameArea()]);
    private readonly DataTransferHelper _helper;

    public NameKeyPipelineTests()
    {
        SetContext();
        var tenants = new Mock<ITenants>();
        var tenant = DataTransferTestSupport.Tenant(TenantKey, "Project", "dev");
        tenant.TenantSalt = "salt-1";
        tenants.Setup(t => t.GetTenantByID(TenantKey)).Returns(tenant);
        _helper = DataTransferTestSupport.Helper(tenants: tenants.Object);
        _items.Here.Add(new TransferExisting("id-a", "a", new JsonObject { ["name"] = "a", ["value"] = "1" }));
        _items.Here.Add(new TransferExisting("id-b", "b", new JsonObject { ["name"] = "b", ["value"] = "1", ["note"] = "here" }));
    }

    public void Dispose() => BlocksContext.ClearContext();

    private static JsonObject Item(string name, string value, string? note = null)
    {
        var item = new JsonObject { ["name"] = name, ["value"] = value };
        if (note is not null) item["note"] = note;
        return item;
    }

    private Task<ImportPreview> Preview(params JsonObject[] items) =>
        new NameKeyImportPreviewer<Names>(_items, _areas, _helper)
            .PreviewAsync(new TransferImportInput(new UnwrappedEnvelope { Items = items }, SamePlace: false), CancellationToken.None);

    private Task<ImportResult> Apply(IReadOnlyList<JsonObject> items, params ImportRowChoice[] rows) =>
        new NameKeyImportHandler<Names>(_items, _areas, _helper, NullLogger<NameKeyImportHandler<Names>>.Instance)
            .ApplyAsync(new TransferImportContext("job-1", "names", "blocks.names", items, [], 1, rows, SamePlace: false), CancellationToken.None);

    [Fact]
    public async Task Rows_are_new_same_changed_or_blocked_by_name_in_any_place()
    {
        var preview = await Preview(Item("new", "1"), Item("a", "1"), Item("B", "2", note: "ignored"), Item("x", "bad"));

        preview.Rows.Select(r => r.Status).Should().Equal(PreviewRow.StatusNew, PreviewRow.StatusSame, PreviewRow.StatusChanged, PreviewRow.StatusBlocked);
        preview.Rows[1].TargetId.Should().Be("id-a");
        preview.Rows[2].Changes.Select(c => c.Field).Should().BeEquivalentTo(["name", "value"]);
        preview.Rows[2].CurrentHash.Should().Be(_helper.ComputeHash(_items.Here[1].Item, ["note"]));
        preview.Rows[3].ReasonCode.Should().Be(DataTransferCodes.ValidationFailed);
        preview.Mode.Should().Be(ImportModes.CreateOrUpdate);
    }

    [Fact]
    public async Task A_keyless_repeated_ambiguous_or_built_in_item_is_blocked()
    {
        _items.Here.Add(new TransferExisting("id-c1", "c", Item("c", "1")));
        _items.Here.Add(new TransferExisting("id-c2", "c", Item("c", "1")));
        _items.Here.Add(new TransferExisting("id-d", "d", Item("d", "1"), BuiltIn: true));

        var preview = await Preview(new JsonObject { ["value"] = "1" }, Item("e", "1"), Item("E", "2"), Item("c", "1"), Item("d", "1"));

        preview.Rows.Select(r => r.ReasonCode).Should().Equal(
            DataTransferCodes.InvalidItem, null, DataTransferCodes.DuplicateInFile, DataTransferCodes.AmbiguousMatch, DataTransferCodes.BuiltIn);
    }

    private sealed class UpdateOnlyArea : TransferArea
    {
        public override string Area => "names";

        public override string Format => "blocks.names";

        public override int FormatVersion => 1;

        public override TransferKeyKind KeyKind => TransferKeyKind.Name;

        public override TransferAreaKind Kind => TransferAreaKind.UpdateOnly;
    }

    [Fact]
    public async Task An_update_only_area_blocks_an_item_not_here_in_the_job_too()
    {
        var areas = new TransferAreaRegistry([new UpdateOnlyArea()]);
        var handler = new NameKeyImportHandler<Names>(_items, areas, _helper, NullLogger<NameKeyImportHandler<Names>>.Instance);

        var result = await handler.ApplyAsync(
            new TransferImportContext("job-1", "names", "blocks.names", [Item("new", "1")], [], 1,
                [new ImportRowChoice { Key = "0", Action = ImportRowChoice.ActionCreate }], SamePlace: false),
            CancellationToken.None);

        result.Rows.Single().Outcome.Should().Be(ImportResultRow.OutcomeFailed);
        _items.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Every_open_row_offers_the_areas_secret_fields()
    {
        var preview = await Preview(Item("new", "1"), Item("x", "bad"));

        preview.Rows[0].Fields.Select(f => f.Field).Should().Equal("secret");
        preview.Rows[1].Fields.Should().BeEmpty();
    }

    [Fact]
    public async Task The_job_creates_ticked_new_rows_updates_ticked_changed_rows_and_skips_the_rest_in_the_areas_order()
    {
        JsonObject[] items = [Item("new", "1"), Item("b", "2"), Item("other", "1")];
        items[1]["first"] = true;
        var hash = (await Preview(items)).Rows[1].CurrentHash;

        var result = await Apply(items,
            new ImportRowChoice { Key = "0", Action = ImportRowChoice.ActionCreate },
            new ImportRowChoice { Key = "1", Action = ImportRowChoice.ActionUpdate, CurrentHash = hash });

        result.Rows.Select(r => r.Outcome).Should().Equal(ImportResultRow.OutcomeCreated, ImportResultRow.OutcomeUpdated, ImportResultRow.OutcomeSkipped);
        result.Rows[0].NewId.Should().Be("new-new");
        result.Rows[1].NewId.Should().Be("id-b");
        result.Rows[2].ReasonCode.Should().Be(DataTransferCodes.SkippedByUser);
        _items.Writes.Should().HaveCount(2);
        _items.Writes[0].Should().StartWith("update id-b");
        (result.Created, result.Updated, result.Skipped).Should().Be((1, 1, 1));
    }

    [Fact]
    public async Task An_unticked_row_written_by_another_row_is_reported_created_or_updated_but_a_blocked_one_stays_skipped()
    {
        JsonObject[] items = [Item("new", "1"), Item("made", "1"), Item("b", "2"), Item("made", "1")];
        _items.Written["made"] = new TransferWrittenByOtherRow("id-made", Created: true);
        _items.Written["b"] = new TransferWrittenByOtherRow("id-b", Created: false);

        var result = await Apply(items, new ImportRowChoice { Key = "0", Action = ImportRowChoice.ActionCreate });

        result.Rows.Select(r => r.Outcome).Should().Equal(
            ImportResultRow.OutcomeCreated, ImportResultRow.OutcomeCreated, ImportResultRow.OutcomeUpdated, ImportResultRow.OutcomeSkipped);
        result.Rows[1].NewId.Should().Be("id-made");
        result.Rows[1].ReasonCode.Should().BeNull();
        result.Rows[2].NewId.Should().Be("id-b");
        (result.Created, result.Updated, result.Skipped).Should().Be((2, 1, 1));
    }

    [Fact]
    public async Task An_item_changed_since_the_review_or_a_refused_choice_fails_its_row_only()
    {
        JsonObject[] items = [Item("b", "2"), Item("new", "1"), Item("a", "1")];

        var result = await Apply(items,
            new ImportRowChoice { Key = "0", Action = ImportRowChoice.ActionUpdate, CurrentHash = "old" },
            new ImportRowChoice { Key = "1", Action = ImportRowChoice.ActionUpdate },
            new ImportRowChoice { Key = "2", Action = ImportRowChoice.ActionCopy });

        result.Rows.Select(r => r.ReasonCode).Should().Equal(DataTransferCodes.TargetChanged, DataTransferCodes.ChoiceNotAllowed, DataTransferCodes.ChoiceNotAllowed);
        _items.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task A_write_that_throws_fails_its_row_with_the_reason_and_the_others_go_on()
    {
        JsonObject[] items = [Item("x", "fail"), Item("y", "missing"), Item("z", "1")];

        var result = await Apply(items,
            new ImportRowChoice { Key = "0", Action = ImportRowChoice.ActionCreate },
            new ImportRowChoice { Key = "1", Action = ImportRowChoice.ActionCreate },
            new ImportRowChoice { Key = "2", Action = ImportRowChoice.ActionCreate });

        result.Rows.Select(r => r.ReasonCode).Should().Equal(DataTransferCodes.CreateFailed, DataTransferCodes.ReferenceMissing, null);
        result.Rows[1].Values!["name"]!.GetValue<string>().Should().Be("m1");
        result.Rows[2].Outcome.Should().Be(ImportResultRow.OutcomeCreated);
    }

    [Fact]
    public async Task A_typed_in_secret_reaches_the_writer_decrypted()
    {
        var typed = _helper.ProtectInput("s3cret");
        typed.Should().NotContain("s3cret");

        await Apply([Item("new", "1")], new ImportRowChoice
        {
            Key = "0",
            Action = ImportRowChoice.ActionCreate,
            Fields = new Dictionary<string, JsonNode?> { ["secret"] = typed },
        });

        _items.Writes.Single().Should().Contain("\"secret\":\"s3cret\"");
    }

    [Fact]
    public void A_protected_input_reads_back_only_in_the_same_tenant()
    {
        var typed = _helper.ProtectInput("value");
        _helper.UnprotectInput(typed).Should().Be("value");

        var act = () => _helper.UnprotectInput("plain");
        act.Should().Throw<System.Security.Cryptography.CryptographicException>();
    }

    [Fact]
    public async Task The_export_writes_the_chosen_items_in_the_areas_file_without_secrets()
    {
        _items.Here[0].Item["secret"] = "never";
        using var output = new MemoryStream();
        var handler = new NameKeyExportHandler<Names>(_items, _areas, _helper, new FixedTimeProvider(DataTransferTestSupport.Now));

        var outcome = await handler.RunAsync(
            new TransferExportContext("job-1", "names", new JsonObject { ["itemIds"] = new JsonArray("id-a") }, 1, output), CancellationToken.None);

        outcome.FileName.Should().Be("names_export_20261203100000.json");
        outcome.ItemCount.Should().Be(1);
        var file = JsonNode.Parse(Encoding.UTF8.GetString(output.ToArray()))!;
        file["format"]!.GetValue<string>().Should().Be("blocks.names");
        file["items"]!.AsArray().Single()!["secret"].Should().BeNull();
        file["maskedValues"]!.AsArray().Single()!["field"]!.GetValue<string>().Should().Be("secret");
        file["source"]!["tenantId"]!.GetValue<string>().Should().Be(TenantKey);
    }

    [Fact]
    public async Task An_export_of_an_id_not_here_is_item_not_found()
    {
        var handler = new NameKeyExportHandler<Names>(_items, _areas, _helper, TimeProvider.System);
        using var output = new MemoryStream();

        var act = () => handler.RunAsync(new TransferExportContext("job-1", "names", new JsonObject { ["itemIds"] = new JsonArray("gone") }, 1, output), CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.ItemNotFound);
        output.Length.Should().Be(0);
    }

    [Fact]
    public async Task The_export_start_queues_the_areas_job_with_the_chosen_ids()
    {
        var jobs = new Mock<IDataTransferJobService>();
        StartExportJob? started = null;
        jobs.Setup(j => j.StartExportAsync(It.IsAny<StartExportJob>(), It.IsAny<CancellationToken>()))
            .Callback<StartExportJob, CancellationToken>((job, _) => started = job)
            .ReturnsAsync(new DataTransferJobStarted("job-1", TransferStatuses.Queued));
        var service = new TransferExportService(_areas, jobs.Object);

        await service.StartAsync("names", new TransferExportRequest { ItemIds = ["a", "a", "b"] }, CancellationToken.None);
        started!.Parameters["itemIds"]!.AsArray().Should().HaveCount(3);
        started.RequestedCount.Should().Be(2);

        await service.StartAsync("names", null, CancellationToken.None);
        started.Parameters.Count.Should().Be(0);
        started.RequestedCount.Should().BeNull();

        var act = () => service.StartAsync("other", null, CancellationToken.None);
        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.HandlerMissing);
    }

    [Fact]
    public void Json_paths_set_get_and_remove_nested_values()
    {
        var item = new JsonObject();
        TransferJsonPath.Set(item, "a.b", "x");
        TransferJsonPath.Get(item, "a.b")!.GetValue<string>().Should().Be("x");
        TransferJsonPath.Remove(item, "a.b").Should().BeTrue();
        TransferJsonPath.Remove(item, "a.b").Should().BeFalse();
        TransferJsonPath.Get(item, "a.c").Should().BeNull();
    }

    [Fact]
    public void Registration_adds_the_area_preview_handlers_and_export_start()
    {
        var services = new ServiceCollection();

        services.AddNameKeyTransfer<NameArea, Names>();

        services.Should().ContainSingle(d => d.ServiceType == typeof(TransferArea));
        services.Should().ContainSingle(d => d.ServiceType == typeof(Names) && d.Lifetime == ServiceLifetime.Scoped);
        services.Should().ContainSingle(d => d.ServiceType == typeof(ITransferImportPreviewer));
        services.Should().ContainSingle(d => d.ServiceType == typeof(ITransferImportHandler));
        services.Should().ContainSingle(d => d.ServiceType == typeof(ITransferExportHandler));
        services.Should().ContainSingle(d => d.ServiceType == typeof(ITransferExportService));
    }
}
