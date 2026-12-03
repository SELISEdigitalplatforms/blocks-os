using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Serialization;

namespace Workflow.DomainService.Nodes.TransformMergeV2
{
    /// <summary>
    /// Saved as camelCase text ("append", "combineByPosition"). Any other value fails the step with a parameter-shape message.
    /// </summary>
    [JsonConverter(typeof(StringEnumConverter), typeof(CamelCaseNamingStrategy))]
    public enum MergeMode
    {
        Append,

        /// <summary>n8n's Merge v3 mode "combine" with Combine By "combineByPosition".</summary>
        CombineByPosition,
    }

    /// <summary>
    /// When Merge outputs: All needs every connected input to have items, Any outputs whatever arrived.
    /// Saved as camelCase text ("all", "any"). Any other value fails the step with a parameter-shape message.
    /// </summary>
    [JsonConverter(typeof(StringEnumConverter), typeof(CamelCaseNamingStrategy))]
    public enum RunWhenMode
    {
        All,
        Any,
    }

    public class TransformMergeV2Parameters
    {
        public MergeMode Mode { get; set; } = MergeMode.Append;

        /// <summary>
        /// Number of inputs, 2 to 10. A double so that a fraction binds instead of failing the parameter shape:
        /// missing means 2, anything else is floored and kept within 2 to 10.
        /// </summary>
        public double? NumberInputs { get; set; }

        /// <summary>Missing means All, the editor's default.</summary>
        public RunWhenMode RunWhen { get; set; } = RunWhenMode.All;

        /// <summary>Combine by Position only; n8n's "options" collection, saved in n8n's shape. Append ignores it.</summary>
        public MergeCombineOptions? Options { get; set; }
    }

    /// <summary>n8n's <c>options</c>: <c>clashHandling.values</c> and <c>includeUnpaired</c>.</summary>
    public class MergeCombineOptions
    {
        /// <summary>Missing when the option was not added: the last input wins, merged deeply.</summary>
        public MergeClashHandling? ClashHandling { get; set; }

        /// <summary>"Include Any Unpaired Items": false pairs up to the shortest input, true up to the longest.</summary>
        public bool IncludeUnpaired { get; set; }
    }

    public class MergeClashHandling
    {
        public MergeClashValues? Values { get; set; }
    }

    /// <summary>n8n's <c>clashHandling.values</c>. Plain text, as n8n reads it.</summary>
    public class MergeClashValues
    {
        /// <summary>"When Field Values Clash": addSuffix, preferInput&lt;N&gt; or preferLast. Anything else prefers the last input.</summary>
        public string? ResolveClash { get; set; }

        /// <summary>"Merging Nested Fields": deepMerge or shallowMerge; anything else merges deeply.</summary>
        public string? MergeMode { get; set; }

        /// <summary>"Minimize Empty Fields": an empty value (null or "") never replaces a value already set.</summary>
        public bool OverrideEmpty { get; set; }
    }
}
