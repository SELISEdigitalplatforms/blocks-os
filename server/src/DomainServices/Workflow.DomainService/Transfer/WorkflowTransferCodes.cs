namespace Workflow.DomainService.Transfer
{
    /// <summary>The codes only the workflow transfer raises (spec #284 6.10); the shared ones are S1's DataTransferCodes.</summary>
    public static class WorkflowTransferCodes
    {
        // Export request.
        public const string ExportSelectionInvalid = "WORKFLOW_EXPORT_SELECTION_INVALID";
        public const string WorkflowNotFound = "WORKFLOW_NOT_FOUND";

        // The old Workflow/Import endpoint.
        public const string PreviewRequired = "PREVIEW_REQUIRED";

        // Preview row reason.
        public const string InvalidItem = "INVALID_ITEM";

        // Preview warnings.
        public const string NodesDropped = "NODES_DROPPED";
        public const string EdgesDropped = "EDGES_DROPPED";
        public const string AlertTargetCleared = "ALERT_TARGET_CLEARED";
        public const string MailboxCleared = "MAILBOX_CLEARED";
        public const string AgentCleared = "AGENT_CLEARED";

        // Apply row reason.
        public const string CreateNotAllowed = "CREATE_NOT_ALLOWED";

        // Apply row reason of an updated row whose new version could not be published (the draft is updated).
        public const string PublishFailed = "PUBLISH_FAILED";
    }
}
