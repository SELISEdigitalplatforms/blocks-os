using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Blocks.Genesis;
using Configuration.DomainService.Organizations;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Scheduler.DomainService.Dtos.Requests;
using Scheduler.DomainService.Services;
using Scheduler.DomainService.Transfer;

namespace Scheduler.DomainService.Tests.Transfer;

/// <summary>The apply job (spec #285 6.6, 12): choices, re-run checks, the Create call and the per-row outcomes.</summary>
public sealed class ScheduleImportApplyHandlerTests : IDisposable
{
    private readonly Mock<IScheduleService> _schedules = new(MockBehavior.Strict);
    private readonly Mock<IOrganizationReader> _organizations = new(MockBehavior.Strict);
    private readonly List<CreateScheduleRequestDto> _created = [];

    public ScheduleImportApplyHandlerTests()
    {
        TestBlocksContext.Set("t1", "u1");
        _organizations.Setup(o => o.GetEnabledAmongAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyCollection<string> ids, CancellationToken _) => ids.Where(id => id == "org-1").ToHashSet());
        CreateAnswers(_ => new BaseMutationResponse { IsSuccess = true, ItemId = "new-" + (_created.Count) });
    }

    public void Dispose() => TestBlocksContext.Clear();

    private void CreateAnswers(Func<CreateScheduleRequestDto, BaseMutationResponse> answer) =>
        _schedules.Setup(s => s.CreateScheduleAsync(It.IsAny<CreateScheduleRequestDto>()))
            .ReturnsAsync((CreateScheduleRequestDto request) =>
            {
                _created.Add(request);
                return answer(request);
            });

    private ScheduleImportApplyHandler Handler() =>
        new(_schedules.Object, ScheduleTransferTestKit.Helper(), _organizations.Object, NullLogger<ScheduleImportApplyHandler>.Instance);

    private static TransferImportContext Context(IReadOnlyList<JsonObject> items, params ImportRowChoice[] rows) =>
        new("job-9", TransferAreas.Scheduler, ScheduleTransferRules.Format, items, [], 1, rows, SamePlace: true);

    private static ImportRowChoice Create(string key, Dictionary<string, JsonNode?>? fields = null) =>
        new() { Key = key, Action = ImportRowChoice.ActionCreate, Fields = fields };

    [Fact]
    public async Task CreatesInactiveWithTheUsersValuesAndSkipsTheRestAsync()
    {
        var result = await Handler().ApplyAsync(
            Context([ScheduleTransferTestKit.Item("A"), ScheduleTransferTestKit.Item("B")],
                Create("0", new Dictionary<string, JsonNode?> { ["webhook.url"] = "https://example.com/hook2" }),
                new ImportRowChoice { Key = "1", Action = ImportRowChoice.ActionSkip }),
            CancellationToken.None);

        result.Format.Should().Be(ScheduleTransferRules.Format);
        result.Created.Should().Be(1);
        result.Skipped.Should().Be(1);
        result.Rows[0].Should().BeEquivalentTo(new ImportResultRow { Key = "0", Name = "A", Outcome = "created", NewId = "new-1" });
        result.Rows[1].Outcome.Should().Be(ImportResultRow.OutcomeSkipped);
        result.Rows[1].ReasonCode.Should().Be(DataTransferCodes.SkippedByUser);
        var request = _created.Should().ContainSingle().Subject;
        request.IsActive.Should().BeFalse();
        request.Name.Should().Be("A");
        request.Webhook.Url.Should().Be("https://example.com/hook2");
        request.Webhook.Method.Should().Be("POST");
        request.Webhook.Headers.Should().Equal(new Dictionary<string, string> { ["X-Api-Key"] = "***" });
        request.Webhook.SigningSecret.Should().BeNull();
        request.TimeZone.Should().Be("Asia/Dhaka");
        request.OrganizationId.Should().Be("default");
        request.Tags.Should().Equal("sync");
        request.Language.Should().Be("en");
        request.StartDate.Should().Be(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        request.Payload.Should().Be("{\"t\":\"{{$VAR.apiToken}}\"}");
    }

    [Fact]
    public async Task ABlockedRowOrANonEditableFieldFailsChoiceNotAllowedAsync()
    {
        var blocked = ScheduleTransferTestKit.Item("B");
        blocked["cronExpression"] = "0 0 9 * * *";

        var result = await Handler().ApplyAsync(
            Context([ScheduleTransferTestKit.Item("A"), blocked, ScheduleTransferTestKit.Item("C")],
                Create("0", new Dictionary<string, JsonNode?> { ["name"] = "renamed" }),
                Create("1"),
                Create("2")),
            CancellationToken.None);

        result.Rows.Select(r => (r.Outcome, r.ReasonCode)).Should().Equal(
            (ImportResultRow.OutcomeFailed, DataTransferCodes.ChoiceNotAllowed),
            (ImportResultRow.OutcomeFailed, DataTransferCodes.ChoiceNotAllowed),
            (ImportResultRow.OutcomeCreated, null));
        _created.Should().ContainSingle().Which.Name.Should().Be("C");
    }

    [Theory]
    [InlineData("cronExpression", "0 0 9 * * *", "CRON_INVALID")]
    [InlineData("timeZone", "Mars/Olympus", "TIME_ZONE_INVALID")]
    [InlineData("webhook.url", "ftp://x", "URL_INVALID")]
    [InlineData("endDate", "2020-01-01T00:00:00Z", "DATE_RANGE_INVALID")]
    public async Task AnInvalidEditedValueFailsItsRowWithTheSameCodeAndWritesNothingAsync(string field, string value, string reason)
    {
        var result = await Handler().ApplyAsync(
            Context([ScheduleTransferTestKit.Item("A")], Create("0", new Dictionary<string, JsonNode?> { [field] = value })),
            CancellationToken.None);

        result.Rows.Single().Should().BeEquivalentTo(new ImportResultRow { Key = "0", Name = "A", Outcome = "failed", ReasonCode = reason });
        _created.Should().BeEmpty();
    }

    [Fact]
    public async Task AStaleOrganizationFailsOnlyItsRowAsync()
    {
        var stale = ScheduleTransferTestKit.Item("B");
        stale["organizationId"] = "org-7";
        var enabled = ScheduleTransferTestKit.Item("C");
        enabled["organizationId"] = "org-1";

        var result = await Handler().ApplyAsync(
            Context([ScheduleTransferTestKit.Item("A"), stale, enabled], Create("0"), Create("1"), Create("2")),
            CancellationToken.None);

        result.Rows.Select(r => r.ReasonCode).Should().Equal(null, ScheduleTransferCodes.OrganizationNotFound, null);
        _created.Select(r => r.OrganizationId).Should().Equal("default", "org-1");
        _organizations.Verify(o => o.GetEnabledAmongAsync(It.Is<IReadOnlyCollection<string>>(ids => ids.Count == 2 && ids.Contains("org-1") && ids.Contains("org-7")), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task EnqueueFailedWithASavedIdCountsAsCreatedAsync()
    {
        CreateAnswers(_ => new BaseMutationResponse { IsSuccess = false, ItemId = "saved-1", Errors = new Dictionary<string, string> { ["enqueue_failed"] = "x" } });

        var result = await Handler().ApplyAsync(Context([ScheduleTransferTestKit.Item("A")], Create("0")), CancellationToken.None);

        result.Rows.Single().Should().BeEquivalentTo(new ImportResultRow { Key = "0", Name = "A", Outcome = "created", NewId = "saved-1" });
    }

    [Theory]
    [InlineData("organization_not_found", "ORGANIZATION_NOT_FOUND")]
    [InlineData("validation_failed", "VALIDATION_FAILED")]
    [InlineData("create_failed", "CREATE_FAILED")]
    [InlineData("Name", "CREATE_FAILED")]
    public async Task ARefusedCreateMapsToItsRowCodeAsync(string error, string reason)
    {
        CreateAnswers(_ => new BaseMutationResponse { IsSuccess = false, Errors = new Dictionary<string, string> { [error] = "detail" } });

        var result = await Handler().ApplyAsync(Context([ScheduleTransferTestKit.Item("A")], Create("0")), CancellationToken.None);

        result.Rows.Single().Should().BeEquivalentTo(new ImportResultRow { Key = "0", Name = "A", Outcome = "failed", ReasonCode = reason });
    }

    [Fact]
    public async Task AnExceptionFailsItsRowAndTheNextRowGoesOnAsync()
    {
        CreateAnswers(request => request.Name == "A"
            ? throw new InvalidOperationException("boom")
            : new BaseMutationResponse { IsSuccess = true, ItemId = "new-b" });

        var result = await Handler().ApplyAsync(
            Context([ScheduleTransferTestKit.Item("A"), ScheduleTransferTestKit.Item("B")], Create("0"), Create("1")),
            CancellationToken.None);

        result.Rows.Select(r => (r.Outcome, r.ReasonCode, r.NewId)).Should().Equal(
            (ImportResultRow.OutcomeFailed, DataTransferCodes.CreateFailed, null),
            (ImportResultRow.OutcomeCreated, null, "new-b"));
        result.Failed.Should().Be(1);
    }

    [Fact]
    public async Task AnUnknownKeyFailsTheWholeJobAsync()
    {
        var act = () => Handler().ApplyAsync(Context([ScheduleTransferTestKit.Item("A")], Create("3")), CancellationToken.None);

        (await act.Should().ThrowAsync<DataTransferException>()).Which.Code.Should().Be(DataTransferCodes.InvalidChoices);
        _created.Should().BeEmpty();
    }
}
