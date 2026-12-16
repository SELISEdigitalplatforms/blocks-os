using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using Configuration.DomainService.Organizations;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Scheduler.DomainService.Dtos.Requests;
using Scheduler.DomainService.Repositories;
using Scheduler.DomainService.Services;
using Scheduler.DomainService.Transfer;

namespace Scheduler.DomainService.Tests.Transfer;

/// <summary>
/// Update mode (spec #285 revision 6.9): a schedule matches only a schedule of this project with its id (a project
/// importing its own export); the hash decides same or changed; an update goes through the existing Update, keeping the
/// active state and the signing secret. Every other item is created new through the unchanged Create.
/// </summary>
public sealed class ScheduleImportUpdateTests : IDisposable
{
    private readonly Mock<IScheduleRepository> _repo = new(MockBehavior.Strict);
    private readonly Mock<IScheduleService> _schedules = new(MockBehavior.Strict);
    private readonly Mock<IOrganizationReader> _organizations = new();
    private readonly List<UpdateScheduleRequestDto> _updated = [];
    private readonly List<CreateScheduleRequestDto> _created = [];
    private Schedule _existing = ScheduleTransferTestKit.Schedule("s1", "Nightly sync");

    public ScheduleImportUpdateTests()
    {
        TestBlocksContext.Set("t1", "u1");
        _repo.Setup(r => r.GetApplicationForExportAsync(It.IsAny<IReadOnlyCollection<string>?>()))
            .ReturnsAsync((IReadOnlyCollection<string>? ids) =>
            {
                var found = (ids ?? []).Contains(_existing.ItemId) ? new List<Schedule> { _existing } : [];
                return new ScheduleExportRead(found, found);
            });
        _repo.Setup(r => r.GetApplicationNamesAsync(It.IsAny<IReadOnlyCollection<string>>())).ReturnsAsync(new HashSet<string>());
        _organizations.Setup(o => o.GetEnabledPageAsync(null, It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        _organizations.Setup(o => o.GetEnabledAmongAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>())).ReturnsAsync(new HashSet<string>());
        _schedules.Setup(s => s.UpdateScheduleAsync(It.IsAny<UpdateScheduleRequestDto>()))
            .ReturnsAsync((UpdateScheduleRequestDto r) =>
            {
                _updated.Add(r);
                return new BaseMutationResponse { IsSuccess = true, ItemId = r.ItemId };
            });
        _schedules.Setup(s => s.CreateScheduleAsync(It.IsAny<CreateScheduleRequestDto>()))
            .ReturnsAsync((CreateScheduleRequestDto r) =>
            {
                _created.Add(r);
                return new BaseMutationResponse { IsSuccess = true, ItemId = "new-1" };
            });
    }

    public void Dispose() => TestBlocksContext.Clear();

    // The schedule as this project exported it.
    private JsonObject OwnExport()
    {
        var item = ScheduleTransferItem.From(_existing);
        ScheduleExportHandler.Mask(item, ScheduleTransferTestKit.Helper());
        return item.ToJson();
    }

    private async Task<PreviewRow> PreviewOne(JsonObject item, bool samePlace = true)
    {
        var service = new ScheduleTransferService(_repo.Object, ScheduleTransferTestKit.Helper(), Mock.Of<IDataTransferJobService>(), _organizations.Object);
        var preview = await service.PreviewAsync([item], [], samePlace, CancellationToken.None);
        preview.Mode.Should().Be(ImportModes.CreateOrUpdate);
        return preview.Rows.Single();
    }

    private Task<ImportResult> Apply(JsonObject item, string action, string? hash) =>
        new ScheduleImportApplyHandler(_schedules.Object, ScheduleTransferTestKit.Helper(), _organizations.Object, NullLogger<ScheduleImportApplyHandler>.Instance, _repo.Object)
            .ApplyAsync(new TransferImportContext("job-1", TransferAreas.Scheduler, ScheduleTransferRules.Format, [item], [], 1,
                [new ImportRowChoice { Key = "0", Action = action, CurrentHash = hash }], SamePlace: true), CancellationToken.None);

    [Fact]
    public async Task OwnScheduleIdFromAnotherPlaceIsNewAsync()
    {
        var row = await PreviewOne(OwnExport(), samePlace: false);

        row.Status.Should().Be(PreviewRow.StatusNew);
        row.TargetId.Should().BeNull();
    }

    [Fact]
    public async Task OwnExportUnchangedIsSameAsync()
    {
        var row = await PreviewOne(OwnExport());

        row.Status.Should().Be(PreviewRow.StatusSame);
        row.TargetId.Should().Be("s1");
        row.Changes.Should().BeEmpty();
    }

    [Fact]
    public async Task EditedOwnExportIsChangedWithItsFieldChangesAsync()
    {
        var item = OwnExport();
        item["cronExpression"] = "30 1 * * *";
        item["webhook"]!["headers"]!["X-Trace"] = "off";

        var row = await PreviewOne(item);

        row.Status.Should().Be(PreviewRow.StatusChanged);
        row.Changes.Select(c => c.Field).Should().BeEquivalentTo("cronExpression", "webhook.headers.X-Trace");
    }

    [Fact]
    public async Task AScheduleOfAnotherProjectIsNewAndCreatedThroughCreateAsync()
    {
        var item = OwnExport();
        item["sourceId"] = "elsewhere";
        (await PreviewOne(item)).Status.Should().Be(PreviewRow.StatusNew);

        var result = await Apply(item, ImportRowChoice.ActionCreate, null);

        result.Created.Should().Be(1);
        _created.Should().ContainSingle();
        _updated.Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateKeepsTheActiveStateAndSigningSecretAsync()
    {
        _existing.IsActive = true;
        var item = OwnExport();
        item["cronExpression"] = "30 1 * * *";
        var row = await PreviewOne(item);

        var result = await Apply(item, ImportRowChoice.ActionUpdate, row.CurrentHash);

        result.Updated.Should().Be(1);
        result.Rows[0].NewId.Should().Be("s1");
        var update = _updated.Single();
        update.ItemId.Should().Be("s1");
        update.CronExpression.Should().Be("30 1 * * *");
        update.IsActive.Should().BeTrue();
        update.Webhook.SigningSecret.Should().Be("s3cret");
        _created.Should().BeEmpty();
    }

    [Fact]
    public async Task AScheduleChangedSinceThePreviewIsNotUpdatedAsync()
    {
        var item = OwnExport();
        item["cronExpression"] = "30 1 * * *";
        var row = await PreviewOne(item);
        _existing = ScheduleTransferTestKit.Schedule("s1", "Renamed here");

        var result = await Apply(item, ImportRowChoice.ActionUpdate, row.CurrentHash);

        result.Rows[0].ReasonCode.Should().Be(DataTransferCodes.TargetChanged);
        _updated.Should().BeEmpty();
    }

    [Fact]
    public async Task CopyCreatesANewScheduleAndUpdateIsRefusedOnANewRowAsync()
    {
        var copied = await Apply(OwnExport(), ImportRowChoice.ActionCopy, null);
        copied.Created.Should().Be(1);

        var item = OwnExport();
        item["sourceId"] = "elsewhere";
        var refused = await Apply(item, ImportRowChoice.ActionUpdate, null);
        refused.Rows[0].ReasonCode.Should().Be(DataTransferCodes.ChoiceNotAllowed);
        _updated.Should().BeEmpty();
    }
}
