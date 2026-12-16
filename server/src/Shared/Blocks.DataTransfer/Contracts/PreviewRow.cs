using System.Text.Json.Nodes;

namespace Blocks.DataTransfer.Contracts;

/// <summary>One item of a preview, in item order.</summary>
public sealed class PreviewRow
{
    public const string StatusNew = "new";
    public const string StatusBlocked = "blocked";
    /// <summary>The item matches an existing target item and differs from it.</summary>
    public const string StatusChanged = "changed";
    /// <summary>The item matches an existing target item and has the same content.</summary>
    public const string StatusSame = "same";

    /// <summary>The item's zero-based index in <c>items</c>, as a string.</summary>
    public string Key { get; set; } = string.Empty;

    public string? Name { get; set; }

    public string Status { get; set; } = StatusNew;

    /// <summary>Required when blocked, null when new.</summary>
    public string? ReasonCode { get; set; }

    /// <summary>Values for the reason text, e.g. <c>{ kind, name }</c> of a missing reference.</summary>
    public IReadOnlyDictionary<string, System.Text.Json.Nodes.JsonNode?>? ReasonValues { get; set; }

    public IReadOnlyList<PreviewWarning> Warnings { get; set; } = [];

    public IReadOnlyList<PreviewRequirement> Requires { get; set; } = [];

    /// <summary>The Keep + Check fields.</summary>
    public IReadOnlyList<PreviewField> Fields { get; set; } = [];

    /// <summary>The matched target item's id, for <c>changed</c> and <c>same</c>.</summary>
    public string? TargetId { get; set; }

    /// <summary>The matched target item's hash (<see cref="IDataTransferHelper.ComputeHash{T}"/>), sent back with an update.</summary>
    public string? CurrentHash { get; set; }

    /// <summary>What an update would change, for <c>changed</c>.</summary>
    public IReadOnlyList<FieldChange> Changes { get; set; } = [];

    /// <summary>The matched target item as the export would write it, for the side-by-side compare.</summary>
    public JsonNode? Current { get; set; }

    /// <summary>The item as the import would save it over the matched item, for the side-by-side compare.</summary>
    public JsonNode? Incoming { get; set; }
}

public sealed class PreviewWarning
{
    public string Code { get; set; } = string.Empty;

    public string? Field { get; set; }

    public IReadOnlyDictionary<string, JsonNode?>? Values { get; set; }
}

public sealed class PreviewRequirement
{
    public const string KindSecret = "secret";

    /// <summary><c>secret</c> or a feature kind.</summary>
    public string Kind { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary><c>null</c> when it could not be checked.</summary>
    public bool? Exists { get; set; }
}

public sealed class PreviewField
{
    /// <summary>The path in the item, e.g. <c>organizationId</c> or <c>webhook.url</c>.</summary>
    public string Field { get; set; } = string.Empty;

    public JsonNode? FileValue { get; set; }

    public JsonNode? TargetValue { get; set; }

    public IReadOnlyList<PreviewOption>? Options { get; set; }

    public PreviewWarning? Warning { get; set; }
}

public sealed class PreviewOption
{
    public JsonNode? Value { get; set; }

    public string? Label { get; set; }
}
