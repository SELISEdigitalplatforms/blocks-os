using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Migration;
using Blocks.Genesis;
using Blocks.Secrets;
using Configuration.DomainService.Shared.Secrets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Configuration.DomainService.Notification.Push.Transfer;

/// <summary>
/// The project's push settings (story #258, build order 7). A project has at most one, so the file has one item with
/// the fixed key <c>push</c>: it is created when the project has none, else updated. Only the on/off switch and the
/// platforms travel. The service-account key is never exported: it may be typed per row and an update without one keeps
/// the key here; the web config never travels and is kept.
/// </summary>
public sealed class PushSettingsTransferArea : TransferArea
{
    public const string Name = "push-settings";

    public const string SecretField = PushSettingsSavePlan.KeyField;

    public override string Area => Name;

    public override string Format => "blocks.os.push-settings";

    public override int FormatVersion => 1;

    public override TransferKeyKind KeyKind => TransferKeyKind.Name;

    public override string? StorageFolder => "Notification";

    public override string JobQueue => Shared.Utilities.Constants.DataTransferQueue;

    public override IReadOnlyCollection<string> SecretFields => [SecretField];
}

/// <summary>The item logic of <see cref="PushSettingsTransferArea"/>: the switch and the platforms.</summary>
public sealed class PushSettingsTransferItems(IPushSettingsService settings, IPushSettingsRepository records) : TransferItems
{
    /// <summary>The key (and id) of the one item.</summary>
    public const string Key = "push";

    public override string Area => PushSettingsTransferArea.Name;

    public override async Task<IReadOnlyList<JsonObject>> ExportAsync(IReadOnlyCollection<string>? ids, CancellationToken ct)
    {
        var here = await HereAsync(ct).ConfigureAwait(false);
        var missing = (ids ?? []).Where(id => here is null || !string.Equals(id, Key, StringComparison.Ordinal)).ToList();
        if (missing.Count > 0) throw NotFound(missing);
        return here is null ? [] : [here.Item];
    }

    public override string? KeyOf(JsonObject item) => Key;

    public override async Task<IReadOnlyList<TransferExisting>> FindAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var here = await HereAsync(ct).ConfigureAwait(false);
        return here is not null && keys.Contains(Key, KeyComparer) ? [here] : [];
    }

    public override async Task<string> CreateAsync(JsonObject item, CancellationToken ct)
    {
        await SaveAsync(item, ct).ConfigureAwait(false);
        return Key;
    }

    public override Task UpdateAsync(TransferExisting existing, JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(existing);
        return SaveAsync(item, ct);
    }

    /// <summary>
    /// Saves the file's switch and platforms with the typed key, if any (none keeps the key here). The service turns
    /// push on with a first key; when the file has it off, a second save turns it off again.
    /// </summary>
    private async Task SaveAsync(JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        var enabled = Flag(item, "enabled");
        var platforms = PlatformsOf(item);
        var key = item[PushSettingsTransferArea.SecretField] is JsonValue v && v.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;

        Saved(await settings.SaveAsync(new SavePushSettingsRequest { Enabled = enabled, Platforms = platforms, ServiceAccountJson = key }, ct).ConfigureAwait(false));
        if (key is not null && !enabled && (await records.GetAsync(ct).ConfigureAwait(false))?.Enabled == true)
        {
            Saved(await settings.SaveAsync(new SavePushSettingsRequest { Enabled = false, Platforms = platforms }, ct).ConfigureAwait(false));
        }
    }

    /// <summary>A refused save names its field; a missing key names the key, which may be typed in the review.</summary>
    private static void Saved(BaseResponse answer)
    {
        if (answer.IsSuccess) return;
        var first = answer.Errors?.FirstOrDefault() ?? default;
        var (field, message) = (first.Key, first.Value);
        var keyMissing = message is PushSettingsSavePlan.KeyNeededToEnable or PushSettingsSavePlan.KeyNeededForPlatform or PushSettingsSavePlan.KeyNeededForWebConfig;
        throw Invalid(keyMissing || string.IsNullOrEmpty(field) ? PushSettingsTransferArea.SecretField : field);
    }

    /// <summary>The settings here as the file carries them; null when the project has none.</summary>
    private async Task<TransferExisting?> HereAsync(CancellationToken ct)
    {
        if (await records.GetAsync(ct).ConfigureAwait(false) is null) return null;
        return new TransferExisting(Key, Key, ItemOf(await settings.GetAsync(ct).ConfigureAwait(false)));
    }

    /// <summary>The switch and the platforms; never the key, the web config, the Firebase project or who uploaded.</summary>
    internal static JsonObject ItemOf(PushSettingsView view) => new()
    {
        ["enabled"] = view.Enabled,
        ["platforms"] = new JsonObject
        {
            ["android"] = view.Platforms.Android,
            ["ios"] = view.Platforms.Ios,
            ["web"] = view.Platforms.Web,
        },
    };

    /// <summary>The file's platforms; null (keep the ones here) when the file has none.</summary>
    private static PushPlatformsModel? PlatformsOf(JsonObject item) => item["platforms"] is JsonObject p
        ? new PushPlatformsModel { Android = Flag(p, "android"), Ios = Flag(p, "ios"), Web = Flag(p, "web") }
        : null;

    internal static bool Flag(JsonObject item, string field) =>
        item[field] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;
}

/// <summary>
/// Reads the project's service-account key in the source for "Copy secrets", as the caller. A new project's settings
/// need the key when the file turns push or Web on (the service refuses it otherwise; Android and iOS are on by default).
/// </summary>
public sealed class PushSettingsSecretReader(IPushSettingsRepository records, IPushSecretWriter writer, ISecretService secrets) : ITransferSecretReader
{
    public string Area => PushSettingsTransferArea.Name;

    public async Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> ReadAsync(IReadOnlyList<JsonObject> items, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(items);
        var value = items.Count == 0 ? null : await KeyAsync(ct).ConfigureAwait(false);
        return [.. items.Select(_ => value is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal) { [PushSettingsTransferArea.SecretField] = value })];
    }

    public bool NeedsSecretToCreate(JsonObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return PushSettingsTransferItems.Flag(item, "enabled")
            || (item["platforms"] is JsonObject platforms && PushSettingsTransferItems.Flag(platforms, "web"));
    }

    /// <summary>The stored key; a record saved before secret ids existed finds it by name, as the service does.</summary>
    private async Task<string?> KeyAsync(CancellationToken ct)
    {
        var record = await records.GetAsync(ct).ConfigureAwait(false);
        if (record is null || !record.HasKey) return null;
        var secretId = string.IsNullOrEmpty(record.SecretId)
            ? await writer.FindIdByNameAsync(record.SecretName, ct).ConfigureAwait(false)
            : record.SecretId;
        return await TransferSecretValue.ReadAsync(secrets, secretId, ct).ConfigureAwait(false);
    }
}

public static class PushSettingsTransferServiceCollectionExtensions
{
    /// <summary>
    /// The push settings transfer area and its secret reader (Api and the os worker part). The push settings service and
    /// what it needs are added only when not there yet: the Api has them from <c>AddConfigurationServices</c>.
    /// </summary>
    public static IServiceCollection AddPushSettingsTransfer(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddBlocksSecrets();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IKeyValueStore, MongoKeyValueStore>();
        services.TryAddSingleton<IPushSettingsRepository, PushSettingsRepository>();
        services.TryAddScoped<IPushSecretWriter, PushSecretWriter>();
        services.TryAddScoped<IPushSettingsService, PushSettingsService>();
        services.AddTransferSecretReader<PushSettingsSecretReader>();
        return services.AddNameKeyTransfer<PushSettingsTransferArea, PushSettingsTransferItems>();
    }
}
