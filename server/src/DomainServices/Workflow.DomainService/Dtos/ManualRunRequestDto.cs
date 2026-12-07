namespace Workflow.DomainService.Dtos
{
    /// <summary>
    /// <c>POST Workflow/ManualRun</c>: queue a test run of the saved draft, starting at the chosen Manual Trigger.
    /// Both members are required; a body without one is answered 400 by model validation.
    /// </summary>
    public class ManualRunRequestDto
    {
        public required string WorkflowId { get; set; }
        /// <summary>The Manual Trigger node the run starts at.</summary>
        public required string NodeId { get; set; }
    }
}
