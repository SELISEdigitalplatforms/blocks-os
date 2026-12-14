namespace Workflow.DomainService.Transfer
{
    /// <summary>The workflow export file (story #258, Phase 3): S1's envelope with this format and version.</summary>
    public static class WorkflowTransferFormat
    {
        public const string Name = "blocks.logic.workflow-export";

        public const int CurrentVersion = 1;

        public const string ContentType = "application/json";
    }
}
