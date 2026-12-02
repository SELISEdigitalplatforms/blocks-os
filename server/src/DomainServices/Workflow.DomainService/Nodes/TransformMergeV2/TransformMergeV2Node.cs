using System.Globalization;
using System.Text.RegularExpressions;
using MongoDB.Bson;
using Workflow.DomainService.Logging;
using Blocks.Genesis.Entities.Logic;

namespace Workflow.DomainService.Nodes.TransformMergeV2
{
    /// <summary>
    /// Merge. Inputs are the target handles merge-handle-target-1..N; a blank target handle counts as input 1.
    /// Items on other handles are ignored and counted. Run When All outputs nothing unless every connected input
    /// 1..N has items; Any outputs whatever arrived.
    /// <list type="bullet">
    /// <item>Append: the items of input 1, then input 2, … input N, each a copy of its source item with that item as its parent.</item>
    /// <item>Combine by Position: n8n Merge v3 "combine" / "combineByPosition". Item k of every input is merged into one item.</item>
    /// </list>
    /// </summary>
    public class TransformMergeV2Node : NodeExecutorBase<TransformMergeV2Parameters>, INodeExecutor
    {
        private static readonly IReadOnlyCollection<string> SupportedVersions = new[] { "v2" };
        private static readonly Regex InputKey = new(@"^merge-handle-target-(\d+)$", RegexOptions.None, TimeSpan.FromSeconds(1));

        public override string NodeType => "merge";

        public override string Version => "v2";

        /// <summary>Merge exists only as v2 (it owns its handle from the start); there is no v1.</summary>
        public IReadOnlyCollection<string> Versions => SupportedVersions;

        public const int MinInputs = 2;
        public const int MaxInputs = 10;

        /// <summary>n8n's hint when Combine by Position pairs no items.</summary>
        public const string NoPairedItemsHint = "Consider enabling \"Include Any Unpaired Items\" in options or check your inputs";

        /// <summary>The number of inputs: missing 2, otherwise floored and kept within 2 to 10, as the editor allows.</summary>
        public static int InputCount(double? numberInputs)
        {
            if (numberInputs is not { } value || double.IsNaN(value)) return MinInputs;
            return (int)Math.Clamp(Math.Floor(value), MinInputs, MaxInputs);
        }

        protected override Task<NodeExecutionResult> ExecuteAsync(NodeExecutionContext context, TransformMergeV2Parameters? nodeparameters)
        {
            // Any other saved mode already failed the parameter shape.
            var parameters = nodeparameters ?? new TransformMergeV2Parameters();
            var inputCount = InputCount(parameters.NumberInputs);

            // Only the handles that are present are visited.
            var ordered = new List<(int Input, int Blank, IReadOnlyList<WorkflowItemExecutionEntity> Items)>();
            var ignored = 0;
            foreach (var (key, items) in context.InputItemsByHandle)
            {
                if (key.Length == 0)
                {
                    ordered.Add((1, 0, items));
                    continue;
                }
                var match = InputKey.Match(key);
                if (match.Success
                    && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var input)
                    && input >= 1 && input <= inputCount)
                {
                    ordered.Add((input, 1, items));
                }
                else
                {
                    ignored += items.Count;
                }
            }

            // Every connected input has an entry, empty when its parent sent nothing (or never ran).
            if (parameters.RunWhen == RunWhenMode.All)
            {
                var countByInput = ordered.GroupBy(entry => entry.Input).Select(group => group.Sum(entry => entry.Items.Count)).ToList();
                var empty = countByInput.Count(count => count == 0);
                if (empty > 0)
                {
                    context.Log.Info(ExecutionLogStages.MergeRunWhenUnmet, "Run When is All: {Empty} of {Inputs} input(s) had no items; nothing was output.",
                        empty, countByInput.Count);
                    return Task.FromResult(NodeExecutionResult.Successful([]));
                }
            }

            // Input k's items in order: the blank handle's first, then merge-handle-target-k's.
            var inputs = Enumerable.Range(1, inputCount)
                .Select(input => ordered.Where(entry => entry.Input == input).OrderBy(entry => entry.Blank).SelectMany(entry => entry.Items).ToList())
                .ToList();

            var result = parameters.Mode == MergeMode.CombineByPosition
                ? CombineByPosition(context, parameters.Options, inputs)
                : Append(context, inputs);

            // Counts only: never handle names, settings or item data.
            if (ignored > 0)
            {
                context.Log.Info(ExecutionLogStages.MergeIgnored, "Ignored {Count} item(s) from inputs above {N} or with unknown names.",
                    ignored, inputCount);
            }

            return Task.FromResult(result);
        }

        private static NodeExecutionResult Append(NodeExecutionContext context, List<List<WorkflowItemExecutionEntity>> inputs)
        {
            var outputItems = new List<NodeOutputItem>();
            foreach (var source in inputs.SelectMany(items => items))
            {
                outputItems.Add(new NodeOutputItem
                {
                    Data = new NodeOutputItemData
                    {
                        Input = source.Data.Output,
                        Output = source.Data.Output?.DeepClone() ?? BsonNull.Value,
                        // As saved: the enum would otherwise be stored as a number.
                        Parameters = context.Parameters,
                    },
                    Branch = "source",
                    ParentItemIds = new List<string> { source.Id },
                });
            }

            context.Log.Info(ExecutionLogStages.MergeApplied, "Appended {Count} item(s) from {Inputs} input(s).",
                outputItems.Count, inputs.Count(items => items.Count > 0));
            return NodeExecutionResult.Successful(outputItems);
        }

        /// <summary>
        /// n8n Merge v3 combineByPosition, step for step: the preferred input is the one named by
        /// "preferInput&lt;N&gt;", otherwise the last; "addSuffix" renames every input's top-level keys to key_&lt;input&gt;;
        /// pairs run to the shortest input (to the longest with Include Any Unpaired Items, a missing item counting as {});
        /// item k merges every input's item k in input order and then the preferred input's item k again, so it wins.
        /// </summary>
        /// <remarks>
        /// As in n8n, the preferred input is taken before the suffixes are added, so with "addSuffix" its keys also
        /// appear without a suffix ({a:1} + {a:2} gives {a_1:1, a_2:2, a:2}). An output that is not a document is
        /// wrapped as {"data": value}. The output item's Input lists every input's item k as it arrived (null when
        /// that input has none); its parents are those items, in input order.
        /// </remarks>
        private static NodeExecutionResult CombineByPosition(NodeExecutionContext context, MergeCombineOptions? options,
            List<List<WorkflowItemExecutionEntity>> inputs)
        {
            var clash = options?.ClashHandling?.Values ?? new MergeClashValues();
            var resolveClash = clash.ResolveClash ?? string.Empty;
            var includeUnpaired = options?.IncludeUnpaired ?? false;

            var preferredIndex = inputs.Count - 1;
            if (resolveClash.Contains("preferInput", StringComparison.Ordinal))
            {
                var number = resolveClash.Replace("preferInput", string.Empty, StringComparison.Ordinal);
                if (!int.TryParse(number, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var input)
                    || input < 1 || input > inputs.Count)
                {
                    return NodeExecutionResult.Failed(
                        $"When Field Values Clash prefers an input that does not exist: {resolveClash} (Number of Inputs is {inputs.Count}).");
                }
                preferredIndex = input - 1;
            }

            var jsons = inputs.Select(items => items.Select(Json).ToList()).ToList();
            var preferred = jsons[preferredIndex];
            var addSuffix = resolveClash == "addSuffix";
            if (addSuffix)
            {
                for (var k = 0; k < jsons.Count; k++)
                {
                    var suffix = (k + 1).ToString(CultureInfo.InvariantCulture);
                    jsons[k] = jsons[k].Select(json => LodashMerge.AddSuffix(json, suffix)).ToList();
                }
            }

            var lengths = inputs.Select(items => items.Count).ToList();
            var entries = includeUnpaired ? lengths.Max() : lengths.Min();
            if (!includeUnpaired && entries == 0)
            {
                context.Log.Info(ExecutionLogStages.MergeNoPairedItems, NoPairedItemsHint);
                return NodeExecutionResult.Successful([]);
            }

            // n8n hides Merging Nested Fields and Minimize Empty Fields with addSuffix and drops hidden values on save;
            // shown, a missing Merging Nested Fields is its default, deepMerge.
            var mergeMode = addSuffix ? null : clash.MergeMode ?? "deepMerge";
            var overrideEmpty = !addSuffix && clash.OverrideEmpty;
            var shallow = mergeMode == "shallowMerge";
            // n8n's selectMergeMethod: an unknown merge mode falls back to a plain deep merge, without the customizer.
            var skipEmpty = overrideEmpty && (shallow || mergeMode == "deepMerge");

            var outputItems = new List<NodeOutputItem>();
            for (var i = 0; i < entries; i++)
            {
                var sources = jsons.Select(items => i < items.Count ? items[i] : new BsonDocument()).ToList();
                sources.Add(i < preferred.Count ? preferred[i] : new BsonDocument());

                var output = new BsonDocument();
                foreach (var source in sources)
                {
                    if (shallow) LodashMerge.Assign(output, source, skipEmpty);
                    else LodashMerge.Merge(output, source, skipEmpty);
                }

                var paired = inputs.Select(items => i < items.Count ? items[i] : null).ToList();
                outputItems.Add(new NodeOutputItem
                {
                    Data = new NodeOutputItemData
                    {
                        Input = new BsonArray(paired.Select(item => item?.Data.Output ?? BsonNull.Value)),
                        Output = output,
                        // As saved: the enum would otherwise be stored as a number.
                        Parameters = context.Parameters,
                    },
                    Branch = "source",
                    ParentItemIds = paired.Where(item => item != null).Select(item => item!.Id).Distinct().ToList(),
                });
            }

            context.Log.Info(ExecutionLogStages.MergeApplied, "Combined {Count} item(s) by position from {Inputs} input(s).",
                outputItems.Count, inputs.Count(items => items.Count > 0));
            return NodeExecutionResult.Successful(outputItems);
        }

        /// <summary>An item's json as n8n sees it: its output when that is a document, otherwise {"data": output}.</summary>
        private static BsonDocument Json(WorkflowItemExecutionEntity item) =>
            item.Data.Output as BsonDocument ?? new BsonDocument("data", item.Data.Output ?? BsonNull.Value);
    }
}
