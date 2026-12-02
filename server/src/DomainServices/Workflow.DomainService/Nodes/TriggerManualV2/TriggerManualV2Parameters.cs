using System.Diagnostics.CodeAnalysis;

namespace Workflow.DomainService.Nodes.TriggerManualV2
{
    /// <summary>
    /// The Manual Trigger has no settings. Its stored parameters are always <c>{}</c>
    /// (<see cref="Utils.WorkflowProcessor"/> clears them on every save and read).
    /// </summary>
    [SuppressMessage("Minor Code Smell", "S2094:Classes should not be empty", Justification = "The node has no parameters by design (#164 6.1); NodeExecutorBase needs a parameters class.")]
    public class TriggerManualV2Parameters
    {
    }
}
