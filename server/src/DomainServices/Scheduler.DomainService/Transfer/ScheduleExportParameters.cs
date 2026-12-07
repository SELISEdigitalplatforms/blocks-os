using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.DataTransfer;

namespace Scheduler.DomainService.Transfer
{
    /// <summary>What the export job reads again: <c>{ "all": true }</c> or <c>{ "itemIds": [...] }</c> (S2 parameters).</summary>
    public sealed class ScheduleExportParameters
    {
        public bool All { get; set; }

        public IReadOnlyList<string>? ItemIds { get; set; }

        public JsonObject ToJson() => JsonSerializer.SerializeToNode(this, DataTransferJson.Options)!.AsObject();

        public static ScheduleExportParameters From(JsonObject? parameters) =>
            parameters?.Deserialize<ScheduleExportParameters>(DataTransferJson.Options) ?? new ScheduleExportParameters();
    }
}
