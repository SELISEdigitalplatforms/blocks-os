using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Jobs;
using Blocks.Genesis.Entities.Logic;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Scheduler.DomainService.Repositories;
using Scheduler.DomainService.Transfer;

namespace Scheduler.DomainService.Tests.Transfer;

/// <summary>The export job (spec #285 6.3, 12): the file's fields, masking, cleared values, limits and failures.</summary>
public sealed class ScheduleExportHandlerTests : IDisposable
{
    private readonly Mock<IScheduleRepository> _repo = new(MockBehavior.Strict);

    public ScheduleExportHandlerTests() => TestBlocksContext.Set("t1", "u1");

    public void Dispose() => TestBlocksContext.Clear();

    private ScheduleExportHandler Handler(int maxItems = 200, long maxBytes = 5 * 1024 * 1024) =>
        new(_repo.Object, ScheduleTransferTestKit.Helper(maxItems, maxBytes), new FixedTime(ScheduleTransferTestKit.Now), NullLogger<ScheduleExportHandler>.Instance);

    /// <summary>The requester's read: each schedule as stored and as viewed (a view may clear fields).</summary>
    private void Read(IReadOnlyList<Schedule> stored, IReadOnlyList<Schedule>? view = null) =>
        _repo.Setup(r => r.GetApplicationForExportAsync(It.IsAny<IReadOnlyCollection<string>?>(), It.IsAny<int>()))
            .ReturnsAsync((IReadOnlyCollection<string>? ids, int limit) =>
            {
                var indexes = Enumerable.Range(0, stored.Count).Where(i => ids is null || ids.Contains(stored[i].ItemId)).Take(limit + 1).ToList();
                return new ScheduleExportRead([.. indexes.Select(i => stored[i])], [.. indexes.Select(i => (view ?? stored)[i])]);
            });

    private static TransferExportContext Context(MemoryStream output, bool all = true, params string[] ids) =>
        new("job-1", TransferAreas.Scheduler, new ScheduleExportParameters { All = all, ItemIds = all ? null : ids }.ToJson(), null, output);

    private static JsonObject File(MemoryStream output) => JsonNode.Parse(Encoding.UTF8.GetString(output.ToArray()))!.AsObject();

    [Fact]
    public async Task ExportAllWritesAV1FileWithExactlyTheTransferFieldsAsync()
    {
        Read([ScheduleTransferTestKit.Schedule("a", "A"), ScheduleTransferTestKit.Schedule("b", "B")]);
        using var output = new MemoryStream();

        var outcome = await Handler().RunAsync(Context(output), CancellationToken.None);

        outcome.Should().Be(new TransferExportOutcome("schedule_export_20261210093005.json", "application/json", 2));
        var file = File(output);
        file["format"]!.GetValue<string>().Should().Be("blocks.logic.schedule-export");
        file["schemaVersion"]!.GetValue<int>().Should().Be(1);
        var item = file["items"]!.AsArray()[0]!.AsObject();
        item.Select(p => p.Key).Should().BeEquivalentTo(
            "sourceId", "name", "description", "organizationId", "tags", "language", "cronExpression", "timeZone", "startDate", "endDate", "payload", "webhook");
        item["webhook"]!.AsObject().Select(p => p.Key).Should().BeEquivalentTo("url", "method", "headers");
        item["timeZone"]!.GetValue<string>().Should().Be("Asia/Dhaka");
        item["startDate"]!.GetValue<string>().Should().Be("2026-12-01T00:00:00.0000000Z");
        file["secretNames"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("apiToken");
    }

    [Fact]
    public async Task ExportNeverWritesTheSigningSecretIdsOrActivityAsync()
    {
        Read([ScheduleTransferTestKit.Schedule("a", "A")]);
        using var output = new MemoryStream();

        await Handler().RunAsync(Context(output), CancellationToken.None);

        Encoding.UTF8.GetString(output.ToArray()).Should().NotContain("s3cret").And.NotContain("someone");
        var items = File(output)["items"]!.ToJsonString();
        items.Should().NotContain("signingSecret").And.NotContain("isActive").And.NotContain("itemId")
            .And.NotContain("\"kind\"").And.NotContain("triggerType").And.NotContain("createdBy").And.NotContain("queue");
    }

    [Fact]
    public async Task ExportMasksLiteralCredentialsAndListsThemAsync()
    {
        var schedule = ScheduleTransferTestKit.Schedule("a", "A");
        schedule.Webhook!.Headers = new Dictionary<string, string> { ["Authorization"] = "Bearer abc", ["X-Key"] = "{{$VAR.key}}", ["X-Trace"] = "on" };
        schedule.Webhook.Url = "https://user:pw@example.com/hook?token=t0k";
        schedule.Payload = "{\"password\":\"hunter2\",\"nested\":{\"apiKey\":\"k1\"},\"ref\":\"{{$VAR.apiToken}}\"}";
        Read([schedule]);
        using var output = new MemoryStream();

        await Handler().RunAsync(Context(output), CancellationToken.None);

        var file = File(output);
        var text = file.ToJsonString();
        text.Should().NotContain("Bearer abc").And.NotContain("hunter2").And.NotContain("k1").And.NotContain(":pw@").And.NotContain("t0k");
        var item = file["items"]![0]!;
        item["webhook"]!["headers"]!["Authorization"]!.GetValue<string>().Should().Be("***");
        item["webhook"]!["headers"]!["X-Key"]!.GetValue<string>().Should().Be("{{$VAR.key}}");
        item["webhook"]!["headers"]!["X-Trace"]!.GetValue<string>().Should().Be("on");
        file["maskedValues"]!.AsArray().Select(m => (m!["field"]!.GetValue<string>(), m["kind"]!.GetValue<string>(), m["itemKey"]!.GetValue<string>()))
            .Should().BeEquivalentTo(new[]
            {
                ("webhook.headers.Authorization", "masked", "0"),
                ("webhook.url", "masked", "0"),
                ("payload.password", "masked", "0"),
                ("payload.nested.apiKey", "masked", "0"),
            });
        file["secretNames"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("key", "apiToken");
    }

    [Fact]
    public async Task ExportListsFieldsClearedByTheRequestersViewWithoutTheirValuesAsync()
    {
        var stored = ScheduleTransferTestKit.Schedule("a", "A");
        stored.Payload = "{\"note\":\"hidden plan\"}";
        var view = ScheduleTransferTestKit.Schedule("a", "A");
        view.Payload = null!;
        view.Description = null;
        Read([stored], [view]);
        using var output = new MemoryStream();

        await Handler().RunAsync(Context(output), CancellationToken.None);

        var file = File(output);
        file.ToJsonString().Should().NotContain("hidden plan");
        file["maskedValues"]!.AsArray().Where(m => m!["kind"]!.GetValue<string>() == "cleared").Select(m => m!["field"]!.GetValue<string>())
            .Should().BeEquivalentTo("description", "payload");
    }

    [Fact]
    public async Task ExportOfASelectionKeepsTheRequestedOrderAsync()
    {
        Read([ScheduleTransferTestKit.Schedule("a", "A"), ScheduleTransferTestKit.Schedule("b", "B")]);
        using var output = new MemoryStream();

        await Handler().RunAsync(Context(output, false, "b", "a"), CancellationToken.None);

        File(output)["items"]!.AsArray().Select(i => i!["name"]!.GetValue<string>()).Should().Equal("B", "A");
    }

    [Fact]
    public async Task ASelectedScheduleGoneAtJobTimeFailsWithScheduleNotFoundAndWritesNothingAsync()
    {
        Read([ScheduleTransferTestKit.Schedule("a", "A")]);
        using var output = new MemoryStream();

        var act = () => Handler().RunAsync(Context(output, false, "a", "gone"), CancellationToken.None);

        var ex = (await act.Should().ThrowAsync<DataTransferException>()).Which;
        ex.Code.Should().Be(ScheduleTransferCodes.ScheduleNotFound);
        output.Length.Should().Be(0);
    }

    [Fact]
    public async Task AllOverTheLimitAtJobTimeIsTooManyItemsAndNeverTruncatedAsync()
    {
        Read([ScheduleTransferTestKit.Schedule("a", "A"), ScheduleTransferTestKit.Schedule("b", "B")]);
        using var output = new MemoryStream();

        var act = () => Handler(maxItems: 1).RunAsync(Context(output), CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.ExportTooManyItems);
        output.Length.Should().Be(0);
    }

    [Fact]
    public async Task AllEmptyAtJobTimeIsExportNoItemsAsync()
    {
        Read([]);
        using var output = new MemoryStream();

        var act = () => Handler().RunAsync(Context(output), CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.ExportNoItems);
        output.Length.Should().Be(0);
    }

    [Fact]
    public async Task AFileOverTheSizeLimitIsExportTooLargeAndWritesNothingAsync()
    {
        Read([ScheduleTransferTestKit.Schedule("a", "A")]);
        using var output = new MemoryStream();

        var act = () => Handler(maxBytes: 200).RunAsync(Context(output), CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.ExportTooLarge);
        output.Length.Should().Be(0);
    }

    [Fact]
    public async Task AnUnexpectedFailureIsRethrownAsync()
    {
        _repo.Setup(r => r.GetApplicationForExportAsync(It.IsAny<IReadOnlyCollection<string>?>(), It.IsAny<int>())).ThrowsAsync(new TimeoutException());
        using var output = new MemoryStream();

        var act = () => Handler().RunAsync(Context(output), CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>();
        output.Length.Should().Be(0);
    }

    [Fact]
    public void TheFileUsesTheSameJsonAsS1()
    {
        var json = JsonSerializer.Serialize(ScheduleTransferItem.From(ScheduleTransferTestKit.Schedule("a", "A")), DataTransferJson.Options);

        json.Should().Contain("\"cronExpression\":\"0 2 * * *\"").And.Contain("\"X-Trace\":\"on\"");
    }
}
