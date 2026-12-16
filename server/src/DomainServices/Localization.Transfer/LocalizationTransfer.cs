using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Localization.DomainService.Services;
using Localization.DomainService.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace Localization.Transfer;

/// <summary>
/// Languages and modules of a project in one file (story #258, build order 1). Found by language code and module name,
/// in any project; ticked rows are created or updated. The default language is the project's own: never exported,
/// never changed by an import.
/// </summary>
public sealed class LocalizationTransferArea : TransferArea
{
    public const string Name = "localization";

    public override string Area => Name;

    public override string Format => "blocks.localization.languages-modules";

    public override int FormatVersion => 1;

    public override TransferKeyKind KeyKind => TransferKeyKind.Name;

    public override string? StorageFolder => "Localization";

    public override string JobQueue => Localization.DomainService.Utilities.Constants.DataTransferQueue;
}

/// <summary>The item logic of <see cref="LocalizationTransferArea"/>: <c>{ kind: "module" | "language", ... }</c>.</summary>
public sealed class LocalizationTransferItems(ILanguageManagementService languages, IModuleManagementService modules) : TransferItems
{
    public const string KindModule = "module";
    public const string KindLanguage = "language";

    /// <summary>The ids of the default language here (read with the items): an update keeps it the default.</summary>
    private readonly HashSet<string> _defaults = new(StringComparer.Ordinal);

    public override string Area => LocalizationTransferArea.Name;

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
        var value = Text(item, Kind(item) switch
        {
            KindModule => "moduleName",
            KindLanguage => "languageCode",
            _ => string.Empty,
        });
        return value is null ? null : KeyOf(Kind(item)!, value);
    }

    public override string? NameOf(JsonObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Kind(item) == KindLanguage ? Text(item, "languageName") ?? Text(item, "languageCode") : Text(item, "moduleName");
    }

    public override async Task<IReadOnlyList<TransferExisting>> FindAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var wanted = keys.ToHashSet(KeyComparer);
        return [.. (await HereAsync().ConfigureAwait(false)).Where(e => wanted.Contains(e.Key))];
    }

    public override Task CheckAsync(IReadOnlyList<TransferItemReview> items, CancellationToken ct)
    {
        foreach (var review in items.Where(r => !r.IsBlocked && Kind(r.Item) == KindLanguage && Text(r.Item, "languageName") is null))
        {
            review.Block(Blocks.DataTransfer.DataTransferCodes.ValidationFailed, new Dictionary<string, JsonNode?> { ["field"] = "languageName" });
        }

        return Task.CompletedTask;
    }

    /// <summary>Modules first, then languages.</summary>
    public override int OrderOf(JsonObject item) => Kind(item) == KindModule ? 0 : 1;

    public override async Task<string> CreateAsync(JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        await SaveAsync(item, null).ConfigureAwait(false);
        var key = KeyOf(item);
        return (await HereAsync().ConfigureAwait(false)).FirstOrDefault(e => KeyComparer.Equals(e.Key, key))?.Id ?? string.Empty;
    }

    public override async Task UpdateAsync(TransferExisting existing, JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(existing);
        if (_defaults.Count == 0) await HereAsync().ConfigureAwait(false);
        await SaveAsync(item, existing).ConfigureAwait(false);
    }

    private async Task SaveAsync(JsonObject item, TransferExisting? existing)
    {
        var answer = Kind(item) == KindModule
            ? await modules.SaveModuleAsync(new SaveModuleRequest
            {
                // A new module gets its id from the service; an existing one keeps its id.
                ItemId = existing?.Id,
                ModuleName = Text(item, "moduleName")!,
                Description = Text(item, "description") ?? string.Empty,
            }).ConfigureAwait(false)
            : await languages.SaveLanguageAsync(new Language
            {
                ItemId = existing?.Id,
                LanguageCode = existing is null ? Text(item, "languageCode")! : Text(existing.Item, "languageCode")!,
                LanguageName = Text(item, "languageName")!,
                // The default stays the project's own.
                IsDefault = existing is not null && _defaults.Contains(existing.Id),
            }).ConfigureAwait(false);
        if (!answer.Success) throw Invalid(answer.ValidationErrors?.FirstOrDefault()?.PropertyName is { Length: > 0 } field ? Camel(field) : Kind(item)!);
    }

    /// <summary>Every module and language here, as the file carries them.</summary>
    private async Task<List<TransferExisting>> HereAsync()
    {
        var here = new List<TransferExisting>();
        foreach (var module in await modules.GetModulesAsync().ConfigureAwait(false))
        {
            var item = new JsonObject { ["kind"] = KindModule, ["moduleName"] = module.ModuleName };
            if (!string.IsNullOrWhiteSpace(module.Description)) item["description"] = module.Description;
            here.Add(new TransferExisting(module.ItemId, KeyOf(KindModule, module.ModuleName), item));
        }

        _defaults.Clear();
        foreach (var language in await languages.GetLanguagesAsync().ConfigureAwait(false))
        {
            var item = new JsonObject { ["kind"] = KindLanguage, ["languageCode"] = language.LanguageCode, ["languageName"] = language.LanguageName };
            here.Add(new TransferExisting(language.ItemId!, KeyOf(KindLanguage, language.LanguageCode), item));
            if (language.IsDefault) _defaults.Add(language.ItemId!);
        }

        return here;
    }

    private static string KeyOf(string kind, string value) => $"{kind}:{value.Trim()}";

    private static string? Kind(JsonObject item) => Text(item, "kind") is { } kind && (kind == KindModule || kind == KindLanguage) ? kind : null;

    private static string? Text(JsonObject item, string field) =>
        item[field] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    private static string Camel(string name) => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];
}

public static class LocalizationTransferServiceCollectionExtensions
{
    /// <summary>The localization transfer area (Api and the localization worker part).</summary>
    public static IServiceCollection AddLocalizationTransfer(this IServiceCollection services) =>
        services.AddNameKeyTransfer<LocalizationTransferArea, LocalizationTransferItems>();
}
