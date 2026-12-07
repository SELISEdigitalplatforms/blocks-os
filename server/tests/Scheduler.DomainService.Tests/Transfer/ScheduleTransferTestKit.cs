using System.Text;
using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Contracts;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using Blocks.Secrets;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace Scheduler.DomainService.Tests.Transfer;

internal sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

/// <summary>Builders shared by the schedule transfer tests: S1's real helper, schedules and items.</summary>
internal static class ScheduleTransferTestKit
{
    public static readonly DateTimeOffset Now = new(2026, 12, 10, 9, 30, 5, TimeSpan.Zero);

    /// <summary>S1's helper. Secrets: the names in <paramref name="existingSecrets"/> exist once; a null store throws (unavailable).</summary>
    public static DataTransferHelper Helper(int maxItems = 200, long maxBytes = 5 * 1024 * 1024, IReadOnlyCollection<string>? existingSecrets = null, bool secretStoreDown = false)
    {
        var secrets = new Mock<ISecretService>();
        if (secretStoreDown)
        {
            secrets.Setup(s => s.FindAsync(It.IsAny<SecretFilter>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("down"));
        }
        else
        {
            secrets.Setup(s => s.FindAsync(It.IsAny<SecretFilter>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((SecretFilter filter, CancellationToken _) => new SecretListResult
                {
                    Data = (existingSecrets ?? []).Where(n => n == filter.Search).Select(n => new SecretResult { Name = n, SecretId = "id-" + n }).ToList(),
                    TotalCount = (existingSecrets ?? []).Count(n => n == filter.Search),
                });
        }

        return new DataTransferHelper(
            Options.Create(new DataTransferOptions { MaxImportItems = maxItems, MaxImportFileBytes = maxBytes }),
            secrets.Object,
            Mock.Of<ITenants>(),
            new FixedTime(Now),
            NullLogger<DataTransferHelper>.Instance);
    }

    public static Schedule Schedule(string id, string name, ScheduleKind kind = ScheduleKind.Application) => new()
    {
        ItemId = id,
        Name = name,
        Description = "about " + name,
        OrganizationId = "default",
        Tags = ["sync"],
        Language = "en",
        CronExpression = "0 2 * * *",
        TimeZone = "Asia/Dhaka",
        StartDate = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
        EndDate = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        Payload = "{\"token\":\"{{$VAR.apiToken}}\"}",
        IsActive = true,
        Kind = kind,
        TriggerType = ScheduleTriggerType.Webhook,
        Webhook = new WebhookConfiguration
        {
            Url = "https://example.com/hook",
            Method = "POST",
            Headers = new Dictionary<string, string> { ["X-Trace"] = "on" },
            SigningSecret = "s3cret",
        },
        CreatedBy = "someone",
    };

    /// <summary>A valid item, as an export writes it.</summary>
    public static JsonObject Item(string name = "Nightly sync") => new()
    {
        ["name"] = name,
        ["description"] = "about it",
        ["organizationId"] = "default",
        ["tags"] = new JsonArray("sync"),
        ["language"] = "en",
        ["cronExpression"] = "0 2 * * *",
        ["timeZone"] = "Asia/Dhaka",
        ["startDate"] = "2026-12-01T00:00:00.0000000Z",
        ["endDate"] = "2027-01-01T00:00:00.0000000Z",
        ["payload"] = "{\"t\":\"{{$VAR.apiToken}}\"}",
        ["webhook"] = new JsonObject
        {
            ["url"] = "https://example.com/hook",
            ["method"] = "POST",
            ["headers"] = new JsonObject { ["X-Api-Key"] = "***" },
        },
    };

    public static IFormFile File(string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        return new FormFile(new MemoryStream(bytes), 0, bytes.Length, "file", "s.json");
    }

    public static PreviewWarning? Warning(this PreviewRow row, string code, string? field = null) =>
        row.Warnings.FirstOrDefault(w => w.Code == code && (field is null || w.Field == field));

    public static PreviewField? Field(this PreviewRow row, string field) => row.Fields.FirstOrDefault(f => f.Field == field);
}
