using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;

namespace Workflow.DomainService.Transfer
{
    /// <summary>
    /// The workflow area: matched by workflow id (only in the project and organization it was exported from), with
    /// Update / Add as a copy / Skip per row, files in Cloud &gt; Default &gt; Workflow. Reads v0 files.
    /// </summary>
    public sealed class WorkflowTransferArea : TransferArea
    {
        public override string Area => TransferAreas.Workflow;

        public override string Format => WorkflowTransferFormat.Name;

        public override int FormatVersion => WorkflowTransferFormat.CurrentVersion;

        public override TransferKeyKind KeyKind => TransferKeyKind.Id;

        public override TransferRowChoice RowChoice => TransferRowChoice.UpdateCopySkip;

        public override string? StorageFolder => "Workflow";

        public override Func<System.Text.Json.Nodes.JsonNode, IReadOnlyList<System.Text.Json.Nodes.JsonObject>?>? ReadLegacy => WorkflowLegacyReader.Read;

        /// <summary>A v0 file lists its masked values; a v1 item keeps only the properties a workflow item has.</summary>
        public override void Prepare(UnwrappedEnvelope envelope, IDataTransferHelper helper)
        {
            ArgumentNullException.ThrowIfNull(envelope);
            if (envelope.IsLegacy)
            {
                envelope.MaskedValues = WorkflowLegacyReader.MaskedValues(envelope.Items, helper);
            }
            else
            {
                envelope.Items = envelope.Items.Select(WorkflowLegacyReader.KnownProperties).ToList();
            }
        }
    }
}
