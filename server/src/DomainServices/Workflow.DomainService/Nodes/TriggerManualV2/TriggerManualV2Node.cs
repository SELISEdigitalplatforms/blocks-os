using Workflow.DomainService.Logging;
using Workflow.DomainService.Utils;
using MongoDB.Bson;
using Blocks.Genesis.Entities.Logic;
using System.Diagnostics.CodeAnalysis;

namespace Workflow.DomainService.Nodes.TriggerManualV2
{
    /// <summary>
    /// Trigger node executor for the Manual Trigger, started by hand from the editor (<c>Workflow/ManualRun</c>
    /// or Execute step). It outputs one item per element of the run's <c>Input</c> (the node's pinned items), or
    /// one empty item <c>{}</c> when <c>Input</c> is missing or empty. It never reads its parameters into the
    /// output and never writes pin data.
    /// </summary>
    public class TriggerManualV2Node : NodeExecutorBase<TriggerManualV2Parameters>, INodeExecutor
    {
        private static readonly IReadOnlyCollection<string> _supportedVersions = new[] { "v2" };

        public override string NodeType => LogicConstants.ManualTriggerNodeType;
        public override string Version => "v2";

        /// <summary>A new type: it exists only as v2; there is no v1.</summary>
        public IReadOnlyCollection<string> Versions => _supportedVersions;

        [SuppressMessage("Design", "CA1031", Justification = "Like every trigger, any failure fails the node with an error item instead of escaping the engine.")]
        protected override Task<NodeExecutionResult> ExecuteAsync(
            NodeExecutionContext context,
            TriggerManualV2Parameters? nodeparameters)
        {
            ArgumentNullException.ThrowIfNull(context);
            try
            {
                var input = context.WorkflowContext.GetValue(LogicConstants.ExecutionInputKey, BsonNull.Value);
                var inputItems = input is BsonArray { Count: > 0 } items
                    ? items.Select(item => item.ToBsonDocument()).ToList()
                    : new List<BsonDocument> { new() };
                context.Log.Info(ExecutionLogStages.TriggerRead, "Read {Count} item(s) for the manual run.", inputItems.Count);

                var outputItems = inputItems.Select(item => new NodeOutputItem
                {
                    Data = new NodeOutputItemData
                    {
                        Input = item,
                        Output = item,
                        Parameters = new BsonDocument(),
                    },
                    Branch = "source",
                    ParentItemIds = null
                }).ToList();

                return Task.FromResult(NodeExecutionResult.Successful(outputItems));
            }
            catch (Exception ex)
            {
                var errorItem = TryBuildErrorOutputItem(null, new BsonDocument(), ex);
                var outputItems = errorItem != null ? new List<NodeOutputItem> { errorItem } : new List<NodeOutputItem>();
                return Task.FromResult(NodeExecutionResult.Failed(ex.Message, outputItems));
            }
        }
    }
}
