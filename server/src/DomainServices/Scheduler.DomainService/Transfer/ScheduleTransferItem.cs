using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.Genesis.Entities.Logic;

namespace Scheduler.DomainService.Transfer
{
    /// <summary>
    /// One schedule in a <c>blocks.logic.schedule-export</c> v1 file (spec #285 6.2). Never carries the id, IsActive, kind,
    /// trigger type, queue, signing secret, audit fields or row access.
    /// </summary>
    public sealed class ScheduleTransferItem
    {
        /// <summary>The schedule's id where it was exported; an import updates the schedule with this id when it is here.</summary>
        public string? SourceId { get; set; }

        public string? Name { get; set; }

        public string? Description { get; set; }

        public string? OrganizationId { get; set; }

        public IReadOnlyList<string>? Tags { get; set; }

        public string? Language { get; set; }

        public string? CronExpression { get; set; }

        public string? TimeZone { get; set; }

        public DateTime? StartDate { get; set; }

        public DateTime? EndDate { get; set; }

        public string? Payload { get; set; }

        public ScheduleTransferWebhook? Webhook { get; set; }

        public static ScheduleTransferItem From(Schedule schedule)
        {
            ArgumentNullException.ThrowIfNull(schedule);
            return new ScheduleTransferItem
            {
                SourceId = schedule.ItemId,
                Name = schedule.Name,
                Description = schedule.Description,
                OrganizationId = schedule.OrganizationId,
                Tags = schedule.Tags,
                Language = schedule.Language,
                CronExpression = schedule.CronExpression,
                TimeZone = schedule.TimeZone,
                StartDate = schedule.StartDate,
                EndDate = schedule.EndDate,
                Payload = schedule.Payload,
                Webhook = schedule.Webhook is null
                    ? null
                    : new ScheduleTransferWebhook
                    {
                        Url = schedule.Webhook.Url,
                        Method = schedule.Webhook.Method,
                        Headers = schedule.Webhook.Headers is null ? null : new Dictionary<string, string>(schedule.Webhook.Headers, StringComparer.Ordinal),
                    },
            };
        }

        /// <summary>The item in S1's wire JSON (camelCase, nulls left out).</summary>
        public JsonObject ToJson() => JsonSerializer.SerializeToNode(this, DataTransferJson.Options)!.AsObject();
    }

    public sealed class ScheduleTransferWebhook
    {
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1056:URI-like properties should not be strings", Justification = "The file keeps the stored URL text byte for byte.")]
        public string? Url { get; set; }

        public string? Method { get; set; }

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "A serialized file shape.")]
        public Dictionary<string, string>? Headers { get; set; }
    }
}
