using System.Buffers;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DataGateway.Rest.Batch;

/// <summary>
/// One <c>$ref</c> of an operation: where it is (a JSON path such as <c>operations[1].input[0].OrderId</c>), the
/// operation it names, and which of its new ItemIds: the one of a single insert or upsert (<see cref="Position"/>
/// null), or the <c>n</c>th of an array insert.
/// </summary>
internal sealed record BatchReference(string Path, string TargetId, int TargetIndex, int? Position);

/// <summary>
/// The <c>$ref</c> objects of a batch (spec §6.2): <c>{ "$ref": "&lt;id&gt;.itemId" }</c> or
/// <c>{ "$ref": "&lt;id&gt;.itemIds[n]" }</c>, anywhere in a <c>where</c>, an <c>input</c> or as an upsert's
/// <c>itemId</c>. <see cref="Validate"/> checks every one before anything runs (step 3); <see cref="Substitute"/>
/// replaces each by the referenced string when its operation runs, before the single routes' readers see the body
/// (<see cref="Parsing.JsonWhereReader"/> refuses keys starting with <c>$</c>).
/// </summary>
internal static partial class BatchReferences
{
    private const string RefKey = "$ref";
    private const string MalformedMessage =
        "A $ref must be an object with exactly one property, \"$ref\": \"<id>.itemId\" or \"<id>.itemIds[n]\".";

    // \z, not $: $ would also accept a trailing line feed.
    [GeneratedRegex(@"^(?<id>[A-Za-z0-9_-]{1,64})\.(?:itemId|itemIds\[(?<n>0|[1-9][0-9]{0,8})\])\z")]
    private static partial Regex RefPattern();

    /// <summary>Whether <paramref name="value"/> is meant as a <c>$ref</c>: an object with a <c>$ref</c> property.</summary>
    public static bool IsReference(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object && value.EnumerateObject().Any(property => property.NameEquals(RefKey));

    /// <summary>
    /// Every operation's references, in request order; the first invalid one refuses the batch with
    /// <c>INVALID_REF</c> at its path.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<BatchReference>> Validate(BatchRequest request)
    {
        var targets = new Dictionary<string, BatchOperation>(StringComparer.Ordinal);
        foreach (var operation in request.Operations)
        {
            if (operation.Id is not null)
                targets[operation.Id] = operation;
        }

        var all = new List<IReadOnlyList<BatchReference>>(request.Operations.Count);
        foreach (var operation in request.Operations)
        {
            var found = new List<BatchReference>();
            var prefix = $"operations[{operation.Index}]";
            Collect(operation.Where, prefix + ".where", operation, targets, found);
            Collect(operation.ItemId, prefix + ".itemId", operation, targets, found);
            Collect(operation.Input, prefix + ".input", operation, targets, found);
            all.Add(found);
        }
        return all;
    }

    private static void Collect(
        JsonElement? element, string path, BatchOperation operation, Dictionary<string, BatchOperation> targets, List<BatchReference> found)
    {
        if (element is not { } value)
            return;
        switch (value.ValueKind)
        {
            case JsonValueKind.Object when IsReference(value):
                found.Add(Check(value, path, operation, targets));
                break;
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                    Collect(property.Value, $"{path}.{SafeName(property)}", operation, targets, found);
                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in value.EnumerateArray())
                    Collect(item, $"{path}[{index++}]", operation, targets, found);
                break;
        }
    }

    private static BatchReference Check(JsonElement value, string path, BatchOperation operation, Dictionary<string, BatchOperation> targets)
    {
        BatchRefusalException Invalid(string message) => BatchRefusalException.InvalidRef(path, message, operation.Index, operation.Id);

        var (targetId, position) = Parse(value) ?? throw Invalid(MalformedMessage);
        if (!targets.TryGetValue(targetId, out var target))
            throw Invalid($"No operation has the id '{targetId}'.");
        if (target.Index >= operation.Index)
            throw Invalid($"Operation '{targetId}' does not run before this one; a $ref may name an earlier operation only.");
        if (target.Kind is not (BatchOperationKind.Insert or BatchOperationKind.Upsert))
            throw Invalid($"Operation '{targetId}' is an {target.Op}; only an insert or an upsert has a new ItemId to reference.");
        if (target.IsArrayInsert)
        {
            var count = target.Input!.Value.GetArrayLength();
            if (position is null)
                throw Invalid($"Operation '{targetId}' inserts an array; reference one of its records as '{targetId}.itemIds[n]'.");
            if (position >= count)
                throw Invalid($"Operation '{targetId}' inserts {count} records; position {position} is past the end.");
        }
        else if (position is not null)
        {
            throw Invalid($"Operation '{targetId}' writes one record; reference it as '{targetId}.itemId'.");
        }
        return new BatchReference(path, targetId, target.Index, position);
    }

    /// <summary>The target id and position of a well-formed <c>$ref</c> object, or null.</summary>
    private static (string Id, int? Position)? Parse(JsonElement value)
    {
        var properties = value.EnumerateObject().ToList();
        if (properties.Count != 1 || properties[0].Value.ValueKind != JsonValueKind.String)
            return null;
        string text;
        try
        {
            text = properties[0].Value.GetString()!;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        var match = RefPattern().Match(text);
        if (!match.Success)
            return null;
        var n = match.Groups["n"];
        return (match.Groups["id"].Value, n.Success ? int.Parse(n.Value, CultureInfo.InvariantCulture) : null);
    }

    /// <summary>A property name for a path; one that is not valid text is shown as <c>?</c> (the reader refuses it later).</summary>
    private static string SafeName(JsonProperty property)
    {
        try
        {
            return property.Name;
        }
        catch (InvalidOperationException)
        {
            return "?";
        }
    }

    /// <summary>
    /// <paramref name="element"/> with every <c>$ref</c> object replaced by the string <paramref name="resolve"/> gives
    /// for its target (operation id and position); everything else is written as it was, repeated properties
    /// included, so the readers refuse the same bodies they refuse on the single routes.
    /// </summary>
    public static JsonElement Substitute(JsonElement element, Func<string, int?, string> resolve)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
            Write(element, writer, resolve);
        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }

    private static void Write(JsonElement element, Utf8JsonWriter writer, Func<string, int?, string> resolve)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object when IsReference(element):
                var (id, position) = Parse(element)!.Value;
                writer.WriteStringValue(resolve(id, position));
                break;
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject())
                {
                    writer.WritePropertyName(Parsing.JsonText.Name(property, string.Empty));
                    Write(property.Value, writer, resolve);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                    Write(item, writer, resolve);
                writer.WriteEndArray();
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }
}
