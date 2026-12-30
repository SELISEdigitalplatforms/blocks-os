using System.Text.Json.Nodes;

namespace Blocks.DataTransfer.Contracts;

/// <summary>An apply: the preview's items plus one choice per item key. There is no idempotency key.</summary>
public sealed class ImportApplyRequest<TItem>
{
    public IReadOnlyList<TItem> Items { get; set; } = [];

    public IReadOnlyList<MaskedValue> MaskedValues { get; set; } = [];

    public int SourceVersion { get; set; }

    public IReadOnlyList<ImportRowChoice> Rows { get; set; } = [];
}

public sealed class ImportRowChoice
{
    public const string ActionCreate = "create";
    public const string ActionSkip = "skip";
    /// <summary>Replace the matched target item (<c>changed</c> or <c>same</c> rows).</summary>
    public const string ActionUpdate = "update";
    /// <summary>Create a new item although it matches a target item.</summary>
    public const string ActionCopy = "copy";

    public string Key { get; set; } = string.Empty;

    public string Action { get; set; } = ActionSkip;

    /// <summary>Keep + Check: the user's value per field. A field not listed keeps the file value.</summary>
    public IReadOnlyDictionary<string, JsonNode?>? Fields { get; set; }

    /// <summary>With <c>update</c>: the preview's <see cref="PreviewRow.CurrentHash"/>, to refuse an update of an item changed since.</summary>
    public string? CurrentHash { get; set; }
}

/// <summary>A choice after <see cref="IDataTransferHelper.ValidateChoices{TItem}"/>: one per item, in item order.</summary>
public sealed class ImportRowChoiceCheck
{
    public string Key { get; set; } = string.Empty;

    /// <summary><c>create</c>, <c>update</c>, <c>copy</c> or <c>skip</c>; an item without a choice is <c>skip</c>.</summary>
    public string Action { get; set; } = ImportRowChoice.ActionSkip;

    /// <summary><c>CHOICE_NOT_ALLOWED</c> when the row's choice is refused, else null.</summary>
    public string? ReasonCode { get; set; }

    /// <summary>The <see cref="ImportRowChoice.CurrentHash"/> sent with an update.</summary>
    public string? CurrentHash { get; set; }

    public IReadOnlyDictionary<string, JsonNode?> Fields { get; set; } = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
}
