using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Blocks.Genesis.Entities.Logic;
using Configuration.DomainService.Organizations;
using FluentAssertions;
using Moq;
using Scheduler.DomainService.Dtos.Requests;
using Scheduler.DomainService.Repositories;
using Scheduler.DomainService.Transfer;

namespace Scheduler.DomainService.Tests.Transfer;

/// <summary>The request side (spec #285 6.3-6.6, 12): export checks, file read, preview rows and the apply request.</summary>
public sealed class ScheduleTransferServiceTests : IDisposable
{
    private readonly Mock<IScheduleRepository> _repo = new(MockBehavior.Strict);
    private readonly Mock<IDataTransferJobService> _jobs = new(MockBehavior.Strict);
    private readonly Mock<IOrganizationReader> _organizations = new(MockBehavior.Strict);

    public ScheduleTransferServiceTests() => TestBlocksContext.Set("t1", "u1");

    public void Dispose() => TestBlocksContext.Clear();

    private ScheduleTransferService Service(DataTransferHelper? helper = null) =>
        new(_repo.Object, helper ?? ScheduleTransferTestKit.Helper(), _jobs.Object, _organizations.Object);

    private void Stored(params Schedule[] schedules) =>
        _repo.Setup(r => r.GetApplicationForExportAsync(It.IsAny<IReadOnlyCollection<string>?>()))
            .ReturnsAsync((IReadOnlyCollection<string>? ids) =>
            {
                var found = schedules.Where(s => ids is null || ids.Contains(s.ItemId)).ToList();
                return new ScheduleExportRead(found, found);
            });

    private void Organizations(params string[] enabled)
    {
        _organizations.Setup(o => o.GetEnabledAmongAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<string> ids, CancellationToken _) => ids.Where(enabled.Contains).ToHashSet());
        _organizations.Setup(o => o.GetEnabledPageAsync(null, 100, It.IsAny<CancellationToken>()))
            .ReturnsAsync([.. enabled.Select(e => new OrganizationSummary(e, "Org " + e))]);
    }

    private void Names(params string[] existing) =>
        _repo.Setup(r => r.GetApplicationNamesAsync(It.IsAny<IReadOnlyCollection<string>>()))
            .ReturnsAsync((IReadOnlyCollection<string> names) => names.Where(existing.Contains).ToHashSet());

    // ---------- Start export ----------

    public static TheoryData<bool?, string[]?> InvalidSelections() => new()
    {
        { null, null },
        { false, null },
        { true, ["a"] },
        { null, [] },
        { null, ["a", "a"] },
        { null, ["a", " "] },
    };

    [Theory]
    [MemberData(nameof(InvalidSelections))]
    public async Task ExportSelectionErrorsAreRefusedBeforeAnyReadAsync(bool? all, string[]? ids)
    {
        var act = () => Service().StartExportAsync(new StartScheduleExportRequestDto { All = all, ItemIds = ids }, CancellationToken.None);

        var ex = (await act.Should().ThrowAsync<DataTransferException>()).Which;
        ex.Code.Should().Be(ScheduleTransferCodes.ExportSelectionInvalid);
        ex.Status.Should().Be(400);
        _repo.VerifyNoOtherCalls();
        _jobs.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExportOfAnUnknownInternalOrHiddenIdIsScheduleNotFoundAndQueuesNothingAsync()
    {
        // The repository reads Application schedules through the requester's view: Internal and hidden ids are not found.
        Stored(ScheduleTransferTestKit.Schedule("a", "A"));

        var act = () => Service().StartExportAsync(new StartScheduleExportRequestDto { ItemIds = ["a", "internal-1"] }, CancellationToken.None);

        var ex = (await act.Should().ThrowAsync<DataTransferException>()).Which;
        ex.Code.Should().Be(ScheduleTransferCodes.ScheduleNotFound);
        ex.Status.Should().Be(400);
        ex.Values!["itemIds"].Should().BeAssignableTo<IEnumerable<string>>().Which.Should().Equal("internal-1");
        _jobs.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExportAllHasNoItemLimitAsync()
    {
        Stored([.. Enumerable.Range(0, 300).Select(i => ScheduleTransferTestKit.Schedule($"s{i}", $"S{i}"))]);
        StartExportJob? started = null;
        _jobs.Setup(j => j.StartExportAsync(It.IsAny<StartExportJob>(), It.IsAny<CancellationToken>()))
            .Callback((StartExportJob job, CancellationToken _) => started = job)
            .ReturnsAsync(new DataTransferJobStarted("job-1", TransferStatuses.Queued));

        await Service().StartExportAsync(new StartScheduleExportRequestDto { All = true }, CancellationToken.None);

        started!.RequestedCount.Should().Be(300);
        _repo.Verify(r => r.GetApplicationForExportAsync(null), Times.Once);
    }

    [Fact]
    public async Task ExportAllWithNoneIsExportNoItemsAsync()
    {
        Stored();

        var act = () => Service().StartExportAsync(new StartScheduleExportRequestDto { All = true }, CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.ExportNoItems);
        _jobs.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExportStartsASchedulerJobWithTheSelectionAndCountAsync()
    {
        Stored(ScheduleTransferTestKit.Schedule("a", "A"), ScheduleTransferTestKit.Schedule("b", "B"));
        StartExportJob? started = null;
        _jobs.Setup(j => j.StartExportAsync(It.IsAny<StartExportJob>(), It.IsAny<CancellationToken>()))
            .Callback((StartExportJob job, CancellationToken _) => started = job)
            .ReturnsAsync(new DataTransferJobStarted("job-1", TransferStatuses.Queued));

        var answer = await Service().StartExportAsync(new StartScheduleExportRequestDto { ItemIds = ["b"] }, CancellationToken.None);

        answer.JobId.Should().Be("job-1");
        started!.Area.Should().Be(TransferAreas.Scheduler);
        started.RequestedCount.Should().Be(1);
        ScheduleExportParameters.From(started.Parameters).ItemIds.Should().Equal("b");
        ScheduleExportParameters.From(started.Parameters).All.Should().BeFalse();
    }

    // ---------- Read ----------

    private static UnwrappedEnvelope Read(string json) =>
        ScheduleTransferTestKit.Helper().Unwrap(System.Text.Encoding.UTF8.GetBytes(json), new ScheduleTransferArea().ReadOptions);

    [Fact]
    public void ReadOfAWorkflowFileIsWrongFormat()
    {
        var act = () => Read("{\"format\":\"blocks.logic.workflow-export\",\"schemaVersion\":1,\"items\":[{}]}");

        act.Should().Throw<DataTransferException>().Which.Code.Should().Be(DataTransferCodes.WrongFormat);
    }

    [Fact]
    public void ReadOfANewerVersionIsUnsupportedVersion()
    {
        var act = () => Read("{\"format\":\"blocks.logic.schedule-export\",\"schemaVersion\":2,\"items\":[{}]}");

        act.Should().Throw<DataTransferException>().Which.Code.Should().Be(DataTransferCodes.UnsupportedVersion);
    }

    [Fact]
    public void ReadAnswersTheItems()
    {
        var file = new JsonObject
        {
            ["format"] = ScheduleTransferRules.Format, ["schemaVersion"] = 1, ["exportedAt"] = "2026-12-01T00:00:00Z",
            ["items"] = new JsonArray(ScheduleTransferTestKit.Item()), ["secretNames"] = new JsonArray("apiToken"), ["maskedValues"] = new JsonArray(),
        };

        var envelope = Read(file.ToJsonString());

        envelope.Items.Should().ContainSingle();
        envelope.SchemaVersion.Should().Be(1);
    }

    [Fact]
    public void TheAreaIsMatchedByIdWithUpdateCopySkipInTheScheduleFolder()
    {
        var area = new ScheduleTransferArea();

        area.KeyKind.Should().Be(Blocks.DataTransfer.Areas.TransferKeyKind.Id);
        area.RowChoice.Should().Be(Blocks.DataTransfer.Areas.TransferRowChoice.UpdateCopySkip);
        area.StorageFolder.Should().Be("Schedule");
    }

    [Fact]
    public async Task ThePreviewerPassesTheFileAndPlaceAsync()
    {
        var service = new Mock<IScheduleTransferService>();
        service.Setup(s => s.PreviewAsync(It.IsAny<IReadOnlyList<JsonObject>>(), It.IsAny<IReadOnlyList<MaskedValue>>(), false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ImportPreview());

        await new ScheduleImportPreviewer(service.Object).PreviewAsync(
            new Blocks.DataTransfer.Areas.TransferImportInput(new UnwrappedEnvelope { Items = [ScheduleTransferTestKit.Item()] }, SamePlace: false), CancellationToken.None);

        service.Verify(s => s.PreviewAsync(It.Is<IReadOnlyList<JsonObject>>(i => i.Count == 1), It.IsAny<IReadOnlyList<MaskedValue>>(), false, It.IsAny<CancellationToken>()));
    }

    // ---------- Preview ----------

    public static TheoryData<string, string?, string> BlockedItems() => new()
    {
        { "webhook", null, ScheduleTransferCodes.ItemInvalid },
        { "webhook", "https://example.com", ScheduleTransferCodes.ItemInvalid },
        { "tags", "sync", ScheduleTransferCodes.ItemInvalid },
        { "startDate", "not a date", ScheduleTransferCodes.ItemInvalid },
        { "name", "  ", ScheduleTransferCodes.NameRequired },
        { "name", null, ScheduleTransferCodes.NameRequired },
        { "cronExpression", "0 0 9 * * *", ScheduleTransferCodes.CronInvalid },
        { "timeZone", "Mars/Olympus", ScheduleTransferCodes.TimeZoneInvalid },
        { "webhook.url", "ftp://x", ScheduleTransferCodes.UrlInvalid },
        { "webhook.url", "/relative", ScheduleTransferCodes.UrlInvalid },
        { "endDate", "2026-11-01T00:00:00Z", ScheduleTransferCodes.DateRangeInvalid },
    };

    [Theory]
    [MemberData(nameof(BlockedItems))]
    public async Task PreviewBlocksAnItemWithItsFirstFailedCheckAndWritesNothingAsync(string field, string? value, string reason)
    {
        ArgumentNullException.ThrowIfNull(field);
        Names();
        Organizations();
        var item = ScheduleTransferTestKit.Item();
        if (value is null && !field.Contains('.', StringComparison.Ordinal)) item.Remove(field);
        else ScheduleTransferRules.SetField(item, field, JsonValue.Create(value));

        var preview = await Service().PreviewAsync([item], [], true, CancellationToken.None);

        var row = preview.Rows.Should().ContainSingle().Subject;
        row.Key.Should().Be("0");
        row.Status.Should().Be(PreviewRow.StatusBlocked);
        row.ReasonCode.Should().Be(reason);
        row.Fields.Should().BeEmpty();
        _repo.Verify(r => r.CreateAsync(It.IsAny<Schedule>()), Times.Never);
        _jobs.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task PreviewReasonsFollowTheCheckOrderAsync()
    {
        Names();
        Organizations();
        var item = ScheduleTransferTestKit.Item("");
        item["cronExpression"] = "bad";
        item["timeZone"] = "Nowhere/None";

        var preview = await Service().PreviewAsync([item], [], true, CancellationToken.None);

        preview.Rows[0].ReasonCode.Should().Be(ScheduleTransferCodes.NameRequired);
    }

    [Fact]
    public async Task PreviewShowsMissingSecretMaskedValueAndSameNameOnANewRowAsync()
    {
        Names("Nightly sync");
        Organizations();

        var preview = await Service().PreviewAsync([ScheduleTransferTestKit.Item()], [], true, CancellationToken.None);

        var row = preview.Rows.Single();
        row.Status.Should().Be(PreviewRow.StatusNew);
        row.ReasonCode.Should().BeNull();
        row.Warning(DataTransferCodes.SecretMissing)!.Values!["name"]!.GetValue<string>().Should().Be("apiToken");
        row.Warning(DataTransferCodes.ValueMasked, "webhook.headers.X-Api-Key").Should().NotBeNull();
        row.Warning(DataTransferCodes.SameNameExists, "name").Should().NotBeNull();
        row.Requires.Should().ContainSingle().Which.Should().BeEquivalentTo(new PreviewRequirement { Kind = "secret", Name = "apiToken", Exists = false });
        preview.Secrets.Missing.Should().Equal("apiToken");
        _repo.Verify(r => r.GetApplicationNamesAsync(It.IsAny<IReadOnlyCollection<string>>()), Times.Once);
    }

    [Fact]
    public async Task PreviewWithTheSecretStoreDownStillAnswersWithUnavailableAsync()
    {
        Names();
        Organizations();

        var preview = await Service(ScheduleTransferTestKit.Helper(secretStoreDown: true)).PreviewAsync([ScheduleTransferTestKit.Item()], [], true, CancellationToken.None);

        var row = preview.Rows.Single();
        row.Status.Should().Be(PreviewRow.StatusNew);
        row.Warning(DataTransferCodes.SecretCheckUnavailable).Should().NotBeNull();
        row.Warning(DataTransferCodes.SecretMissing).Should().BeNull();
        row.Requires.Single().Exists.Should().BeNull();
        preview.Secrets.Unavailable.Should().BeTrue();
    }

    [Fact]
    public async Task PreviewListsMaskedAndClearedValuesAndLiteralCredentialsAsync()
    {
        Names();
        Organizations();
        var item = ScheduleTransferTestKit.Item();
        item["webhook"]!["headers"] = new JsonObject { ["Authorization"] = "Bearer abc" };
        item["webhook"]!["url"] = "https://user:pw@example.com/hook";
        item["payload"] = "{\"password\":\"hunter2\"}";

        var preview = await Service().PreviewAsync(
            [item],
            [new MaskedValue { ItemKey = "0", Field = "description", Kind = MaskedValue.KindCleared }],
            true,
            CancellationToken.None);

        var row = preview.Rows.Single();
        row.Warning(DataTransferCodes.ValueCleared, "description").Should().NotBeNull();
        row.Warning(DataTransferCodes.LiteralCredential, "webhook.headers.Authorization").Should().NotBeNull();
        row.Warning(DataTransferCodes.LiteralCredential, "webhook.url").Should().NotBeNull();
        row.Warning(DataTransferCodes.LiteralCredential, "payload.password").Should().NotBeNull();
        row.Field("webhook.headers")!.Warning!.Code.Should().Be(DataTransferCodes.LiteralCredential);
    }

    [Fact]
    public async Task PreviewWarnsOfAnOrganizationNotEnabledAndOffersTheTargetOptionsAsync()
    {
        Names();
        Organizations("org-1");
        var item = ScheduleTransferTestKit.Item();
        item["organizationId"] = "org-7";

        var preview = await Service().PreviewAsync([item], [], true, CancellationToken.None);

        var row = preview.Rows.Single();
        row.Status.Should().Be(PreviewRow.StatusNew);
        row.Warning(ScheduleTransferCodes.OrganizationNotFound, "organizationId").Should().NotBeNull();
        var field = row.Field("organizationId")!;
        field.FileValue!.GetValue<string>().Should().Be("org-7");
        field.TargetValue.Should().BeNull();
        field.Options!.Select(o => o.Value!.GetValue<string>()).Should().Equal("default", "org-1");
        row.Fields.Select(f => f.Field).Should().Equal(ScheduleTransferRules.EditableFields);
        _organizations.Verify(o => o.GetEnabledAmongAsync(It.Is<IReadOnlyCollection<string>>(ids => ids.Count == 1 && ids.Contains("org-7")), It.IsAny<CancellationToken>()), Times.Once);
        _organizations.Verify(o => o.GetEnabledPageAsync(null, 100, It.IsAny<CancellationToken>()), Times.Once);
    }
}
