using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Localization.DomainService.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Localization.Transfer;

/// <summary>
/// The glossary of a project (story #258, build order 2). Found by name (trimmed, ignoring case), in any project;
/// ticked rows are created or updated. Modules travel by name and must be here before the import.
/// </summary>
public sealed class GlossaryTransferArea : TransferArea
{
    public const string Name = "glossary";

    public override string Area => Name;

    public override string Format => "blocks.localization.glossary";

    public override int FormatVersion => 1;

    public override TransferKeyKind KeyKind => TransferKeyKind.Name;

    public override string? StorageFolder => "Localization";

    public override string JobQueue => Localization.DomainService.Utilities.Constants.DataTransferQueue;
}

/// <summary>
/// The item logic of <see cref="GlossaryTransferArea"/>: one glossary entry with its terminology, its modules by name.
/// One instance serves one import message (scoped), so every save it makes shares one history operation id.
/// </summary>
public sealed class GlossaryTransferItems(IGlossaryManagementService glossaries, IModuleManagementService modules) : TransferItems
{
    private readonly GlossaryChangeOrigin _origin = GlossaryChangeOrigin.NewImport();
    private Dictionary<string, string>? _moduleIds;
    private Dictionary<string, string>? _moduleNames;

    public override string Area => GlossaryTransferArea.Name;

    public override async Task<IReadOnlyList<JsonObject>> ExportAsync(IReadOnlyCollection<string>? ids, CancellationToken ct)
    {
        var all = await HereAsync().ConfigureAwait(false);
        if (ids is null) return [.. all.Select(e => e.Item)];

        var byId = all.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var missing = ids.Where(id => !byId.ContainsKey(id)).ToList();
        if (missing.Count > 0) throw NotFound(missing);
        return [.. ids.Select(id => byId[id].Item)];
    }

    public override string? KeyOf(JsonObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Text(item, "name") is { } name ? Glossary.NormalizeName(name) : null;
    }

    public override async Task<IReadOnlyList<TransferExisting>> FindAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var wanted = keys.ToHashSet(KeyComparer);
        return [.. (await HereAsync().ConfigureAwait(false)).Where(e => wanted.Contains(e.Key))];
    }

    /// <summary>A module the entry names must be here.</summary>
    public override async Task CheckAsync(IReadOnlyList<TransferItemReview> items, CancellationToken ct)
    {
        var ids = await ModuleIdsAsync().ConfigureAwait(false);
        foreach (var review in items.Where(r => !r.IsBlocked))
        {
            var missing = Modules(review.Item).FirstOrDefault(name => !ids.ContainsKey(name));
            if (missing is not null)
            {
                review.Block(DataTransferCodes.ReferenceMissing, new Dictionary<string, JsonNode?> { ["kind"] = "module", ["name"] = missing });
            }
        }
    }

    public override async Task<string> CreateAsync(JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        await SaveAsync(item, null).ConfigureAwait(false);
        var key = KeyOf(item);
        return (await HereAsync().ConfigureAwait(false)).FirstOrDefault(e => KeyComparer.Equals(e.Key, key))?.Id ?? string.Empty;
    }

    public override Task UpdateAsync(TransferExisting existing, JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(existing);
        return SaveAsync(item, existing.Id);
    }

    private async Task SaveAsync(JsonObject item, string? id)
    {
        var moduleIds = await ModuleIdsAsync().ConfigureAwait(false);
        var modulesOfItem = new List<string>();
        foreach (var name in Modules(item))
        {
            if (!moduleIds.TryGetValue(name, out var moduleId)) throw Missing("module", name);
            modulesOfItem.Add(moduleId);
        }

        // Every field is sent: an empty list or text clears what the file does not have, so the entry matches the file.
        var answer = await glossaries.SaveGlossaryAsync(new Glossary
        {
            ItemId = id,
            Name = Text(item, "name")!,
            Language = Text(item, "language"),
            Type = Text(item, "type"),
            Context = Text(item, "context"),
            AdditionalNote = Text(item, "additionalNote"),
            IsGlobal = item["isGlobal"] is JsonValue global && global.TryGetValue<bool>(out var isGlobal) && isGlobal,
            ModuleIds = modulesOfItem,
            Rule = Text(item, "rule"),
            CaseSensitive = item["caseSensitive"] is JsonValue sensitive && sensitive.TryGetValue<bool>(out var caseSensitive) ? caseSensitive : null,
            Variants = Texts(item["variants"]),
            Translations = [.. (item["translations"] as JsonArray ?? []).OfType<JsonObject>().Select(t => new GlossaryTranslationDto
            {
                Language = Text(t, "language") ?? string.Empty,
                Value = Text(t, "value") ?? string.Empty,
                ForbiddenValues = Texts(t["forbiddenValues"]),
            })],
            Status = Text(item, "status"),
            PartOfSpeech = Text(item, "partOfSpeech") ?? string.Empty,
            UsageExamples = Texts(item["usageExamples"]),
        }, _origin).ConfigureAwait(false);
        if (!answer.Success) throw Invalid(answer.ValidationErrors?.FirstOrDefault()?.PropertyName is { Length: > 0 } field ? Camel(field) : "name");
    }

    /// <summary>Every glossary entry here, as the file carries it.</summary>
    private async Task<List<TransferExisting>> HereAsync()
    {
        await ModuleIdsAsync().ConfigureAwait(false);
        var here = new List<TransferExisting>();
        var request = new GetGlossariesRequest { PageNumber = 0, PageSize = GlossaryManagementService.MaxGetsPageSize, SortBy = "createDate", SortDescending = false };
        while (true)
        {
            var page = await glossaries.GetGlossariesAsync(request).ConfigureAwait(false);
            here.AddRange(page.Items.Where(g => g.ItemId is not null).Select(g => new TransferExisting(g.ItemId!, Glossary.NormalizeName(g.Name), ItemOf(g))));
            if (page.Items.Count < request.PageSize || here.Count >= page.TotalCount) return here;
            request.PageNumber++;
        }
    }

    private JsonObject ItemOf(Glossary glossary)
    {
        var item = new JsonObject { ["name"] = glossary.Name };
        Put(item, "language", glossary.Language);
        Put(item, "type", glossary.Type);
        Put(item, "context", glossary.Context);
        Put(item, "additionalNote", glossary.AdditionalNote);
        item["isGlobal"] = glossary.IsGlobal;
        var names = (glossary.ModuleIds ?? []).Select(id => _moduleNames!.GetValueOrDefault(id)).OfType<string>().ToList();
        if (names.Count > 0) item["modules"] = Array(names);
        Put(item, "rule", glossary.Rule);
        if (glossary.CaseSensitive is { } caseSensitive) item["caseSensitive"] = caseSensitive;
        if (glossary.Variants is { Count: > 0 } variants) item["variants"] = Array(variants);
        if (glossary.Translations is { Count: > 0 } translations)
        {
            item["translations"] = new JsonArray([.. translations.Select(t =>
            {
                var translation = new JsonObject { ["language"] = t.Language, ["value"] = t.Value };
                if (t.ForbiddenValues.Count > 0) translation["forbiddenValues"] = Array(t.ForbiddenValues);
                return (JsonNode)translation;
            })]);
        }

        Put(item, "status", glossary.Status);
        Put(item, "partOfSpeech", glossary.PartOfSpeech);
        if (glossary.UsageExamples is { Count: > 0 } examples) item["usageExamples"] = Array(examples);
        return item;
    }

    /// <summary>Module name → id here, and back; read once per job.</summary>
    private async Task<Dictionary<string, string>> ModuleIdsAsync()
    {
        if (_moduleIds is not null) return _moduleIds;
        var here = await modules.GetModulesAsync().ConfigureAwait(false);
        _moduleNames = here.Where(m => m.ItemId is not null && !string.IsNullOrWhiteSpace(m.ModuleName))
            .ToDictionary(m => m.ItemId, m => m.ModuleName.Trim(), StringComparer.Ordinal);
        _moduleIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, name) in _moduleNames) _moduleIds.TryAdd(name, id);
        return _moduleIds;
    }

    private static IEnumerable<string> Modules(JsonObject item) => Texts(item["modules"]).Distinct(StringComparer.OrdinalIgnoreCase);

    private static void Put(JsonObject item, string field, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) item[field] = value;
    }

    private static JsonArray Array(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode)v)]);

    private static List<string> Texts(JsonNode? node) =>
        [.. (node as JsonArray ?? []).OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var text) ? text.Trim() : null).OfType<string>().Where(t => t.Length > 0)];

    private static string? Text(JsonObject item, string field) =>
        item[field] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    private static string Camel(string name) => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];
}

public static class GlossaryTransferServiceCollectionExtensions
{
    /// <summary>The glossary transfer area (Api and the localization worker part).</summary>
    public static IServiceCollection AddGlossaryTransfer(this IServiceCollection services) =>
        services.AddNameKeyTransfer<GlossaryTransferArea, GlossaryTransferItems>();
}
