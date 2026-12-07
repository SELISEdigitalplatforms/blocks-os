using System.Text.Json.Nodes;

namespace Blocks.DataTransfer.Contracts;

/// <summary>One item of a preview, in item order.</summary>
public sealed class PreviewRow
{
    public const string StatusNew = "new";
    public const string StatusBlocked = "blocked";

    /// <summary>The item's zero-based index in <c>items</c>, as a string.</summary>
    public string Key { get; set; } = string.Empty;

    public string? Name { get; set; }

    public string Status { get; set; } = StatusNew;

    /// <summary>Required when blocked, null when new.</summary>
    public string? ReasonCode { get; set; }

    public IReadOnlyList<PreviewWarning> Warnings { get; set; } = [];

    public IReadOnlyList<PreviewRequirement> Requires { get; set; } = [];

    /// <summary>The Keep + Check fields.</summary>
    public IReadOnlyList<PreviewField> Fields { get; set; } = [];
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
