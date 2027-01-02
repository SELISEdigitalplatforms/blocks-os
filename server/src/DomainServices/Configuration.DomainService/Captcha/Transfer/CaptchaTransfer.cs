using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Migration;
using Blocks.Genesis;
using Blocks.Secrets;
using Configuration.DomainService.ApiVerification;
using Configuration.DomainService.Captcha.RequestModel;
using Configuration.DomainService.Captcha.ResponseModel;
using Configuration.DomainService.Captcha.Services;
using Configuration.DomainService.Captcha.V3;
using Configuration.DomainService.Captcha.Validators;
using Configuration.DomainService.Shared.Secrets;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Configuration.DomainService.Captcha.Transfer;

/// <summary>
/// The project's CAPTCHA configurations, moved by an environment migration (no import/export page). Found by provider
/// (any case), in any project; ticked rows are created or updated through <see cref="ICaptchaConfigService"/>. The
/// captcha secret is never exported: it may be given per row, and an update without one keeps the secret here. Items
/// are written in the order blocks-iam reads them (by id), so a create keeps which enabled one comes first. The
/// reCAPTCHA v3 settings are one more item, provider <c>recaptcha-v3</c> (blocks-os#653 §6.7).
/// </summary>
public sealed class CaptchaTransferArea : TransferArea
{
    public const string Name = "captcha";

    public const string SecretField = "captchaSecret";

    public override string Area => Name;

    public override string Format => "blocks.os.captcha";

    public override int FormatVersion => 1;

    public override TransferKeyKind KeyKind => TransferKeyKind.Name;

    public override string? StorageFolder => "Captcha";

    public override string JobQueue => Shared.Utilities.Constants.DataTransferQueue;

    public override IReadOnlyCollection<string> SecretFields => [SecretField];
}

/// <summary>The item logic of <see cref="CaptchaTransferArea"/>: one configuration without its secret.</summary>
public sealed class CaptchaTransferItems(ICaptchaConfigService captcha, ICaptchaV3ConfigService v3) : TransferItems
{
    private const string ProviderField = "provider";
    private const string IsEnableField = "isEnable";
    private const string CaptchaKeyField = "captchaKey";
    private const string ThresholdField = "threshold";

    /// <summary>The id of the v3 item here; the v3 settings have no id of their own in the address.</summary>
    public const string V3Id = CaptchaV3Store.StoreKey;

    public override string Area => CaptchaTransferArea.Name;

    /// <summary>
    /// v3 settings that are on are written before today's configurations and v3 settings that are off after them, so
    /// that a target where rules need captcha is not refused only because of the order (spec §6.7).
    /// </summary>
    public override int OrderOf(JsonObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!IsV3(KeyOfItem(item))) return 0;
        return IsEnabled(item) ? -1 : 1;
    }

    public override async Task<IReadOnlyList<JsonObject>> ExportAsync(IReadOnlyCollection<string>? ids, CancellationToken ct)
    {
        var all = await HereAsync(ct).ConfigureAwait(false);
        if (ids is null) return [.. all.Select(e => e.Item)];

        var byId = all.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var missing = ids.Where(id => !byId.ContainsKey(id)).ToList();
        if (missing.Count > 0) throw NotFound(missing);
        return [.. ids.Select(id => byId[id].Item)];
    }

    public override string? KeyOf(JsonObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return KeyOfItem(item);
    }

    public override async Task<IReadOnlyList<TransferExisting>> FindAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var wanted = keys.ToHashSet(KeyComparer);
        return [.. (await HereAsync(ct).ConfigureAwait(false)).Where(e => wanted.Contains(e.Key))];
    }

    public override async Task<string> CreateAsync(JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (IsV3(KeyOfItem(item)))
        {
            await SaveV3Async(item, ct).ConfigureAwait(false);
            return V3Id;
        }

        return (await SaveAsync(RequestOf(item), ct).ConfigureAwait(false)).Id;
    }

    public override async Task UpdateAsync(TransferExisting existing, JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(item);
        if (IsV3(KeyOfItem(item)))
        {
            await SaveV3Async(item, ct).ConfigureAwait(false);
            return;
        }

        var request = RequestOf(item);
        request.Id = existing.Id;
        await SaveAsync(request, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Saves the v3 item through the v3 service; its refusals name their field. Settings that are on but come without
    /// a secret are saved switched off unless the v3 settings here already have an active secret (spec §6.7, C11). An
    /// item without a threshold fails with <c>threshold</c>: the default is not used.
    /// </summary>
    private async Task SaveV3Async(JsonObject item, CancellationToken ct)
    {
        if (item[ThresholdField] is not JsonValue rawThreshold || !rawThreshold.TryGetValue<double>(out var threshold))
        {
            throw Invalid(ThresholdField);
        }

        var request = new SaveCaptchaV3ConfigRequest
        {
            IsEnable = IsEnabled(item),
            CaptchaKey = Text(item, CaptchaKeyField) ?? string.Empty,
            Threshold = threshold,
            CaptchaSecret = Text(item, CaptchaTransferArea.SecretField),
        };
        if (request.IsEnable && request.CaptchaSecret is null)
        {
            var here = await v3.GetAsync(ct).ConfigureAwait(false);
            request.IsEnable = here?.SecretStatus == LinkedSecretStatus.Active;
        }

        var outcome = await RefusingAsync(() => v3.SaveAsync(request, ct)).ConfigureAwait(false);
        if (outcome.IsOk) return;
        throw outcome.ErrorCode switch
        {
            CaptchaV3ErrorCodes.ThresholdInvalid => Invalid(ThresholdField),
            CaptchaV3ErrorCodes.SiteKeyRequired => Invalid(CaptchaKeyField),
            _ => Invalid(CaptchaTransferArea.SecretField),
        };
    }

    /// <summary>Saves through the service; a refused save names its field.</summary>
    private Task<CaptchaConfigResult> SaveAsync(SaveCaptchaConfigRequest request, CancellationToken ct) =>
        RefusingAsync(() => captcha.SaveAsync(request, ct));

    /// <summary>Runs a save; a refusal of the rules (spec §6.5) or of the secret store becomes the row's reason.</summary>
    private static async Task<T> RefusingAsync<T>(Func<Task<T>> save)
    {
        try
        {
            return await save().ConfigureAwait(false);
        }
        catch (CaptchaRequiredByApiRulesException ex)
        {
            // Refused like any other row, with the code and the number of rules that need captcha (spec §6.5).
            throw new DataTransferException(
                CaptchaRequiredByApiRulesException.Code,
                Microsoft.AspNetCore.Http.StatusCodes.Status409Conflict,
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["count"] = ex.Count });
        }
        catch (SecretValidationException ex)
        {
            throw ex.ReasonCode switch
            {
                "NOT_FOUND" => new DataTransferException(DataTransferCodes.TargetChanged, Microsoft.AspNetCore.Http.StatusCodes.Status400BadRequest),
                "VALIDATION_FAILED" => Invalid(ProviderField),
                _ => Invalid(CaptchaTransferArea.SecretField),
            };
        }
    }

    /// <summary>The file's configuration; an empty secret keeps the one here on an update.</summary>
    private static SaveCaptchaConfigRequest RequestOf(JsonObject item) => new()
    {
        Provider = KeyOfItem(item) ?? string.Empty,
        IsEnable = item[IsEnableField] is JsonValue value && value.TryGetValue<bool>(out var enabled) && enabled,
        CaptchaKey = Text(item, CaptchaKeyField) ?? string.Empty,
        CaptchaGenerator = Text(item, "captchaGenerator") ?? string.Empty,
        CaptchaSecret = Text(item, CaptchaTransferArea.SecretField),
    };

    internal static string? KeyOfItem(JsonObject item) => Text(item, ProviderField)?.Trim();

    /// <summary>The provider name reserved for the v3 settings in the copy, ignoring case.</summary>
    internal static bool IsV3(string? provider) =>
        string.Equals(provider?.Trim(), CaptchaV3ConfigService.ProviderName, StringComparison.OrdinalIgnoreCase);

    private static bool IsEnabled(JsonObject item) =>
        item[IsEnableField] is JsonValue value && value.TryGetValue<bool>(out var enabled) && enabled;

    /// <summary>
    /// Every configuration here, as the file carries it, in the order blocks-iam reads them (by id), then the v3
    /// settings. A record of today's configuration with the v3 provider name is not copied.
    /// </summary>
    private async Task<List<TransferExisting>> HereAsync(CancellationToken ct)
    {
        List<TransferExisting> here = [.. (await captcha.GetListAsync(ct).ConfigureAwait(false))
            .Where(c => !string.IsNullOrWhiteSpace(c.Id) && !string.IsNullOrWhiteSpace(c.Provider) && !IsV3(c.Provider))
            .OrderBy(c => c.Id, StringComparer.Ordinal)
            .Select(c => new TransferExisting(c.Id, c.Provider.Trim(), ItemOf(c)))];
        var settings = await v3.GetAsync(ct).ConfigureAwait(false);
        if (settings is not null)
        {
            here.Add(new TransferExisting(V3Id, CaptchaV3ConfigService.ProviderName, V3ItemOf(settings)));
        }

        return here;
    }

    /// <summary>Provider, switch, site key and threshold of the v3 settings; never the secret, its id or its status.</summary>
    internal static JsonObject V3ItemOf(CaptchaV3ConfigResult settings) => new()
    {
        [ProviderField] = CaptchaV3ConfigService.ProviderName,
        [IsEnableField] = settings.IsEnable,
        [CaptchaKeyField] = settings.CaptchaKey,
        [ThresholdField] = settings.Threshold,
    };

    /// <summary>Provider, switch, site key and generator; never the secret id or its status.</summary>
    internal static JsonObject ItemOf(CaptchaConfigResult config) => new()
    {
        [ProviderField] = config.Provider,
        [IsEnableField] = config.IsEnable,
        [CaptchaKeyField] = config.CaptchaKey,
        ["captchaGenerator"] = config.CaptchaGenerator,
    };

    /// <summary>Text as the file has it; null when blank.</summary>
    private static string? Text(JsonObject item, string field) =>
        item[field] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;
}

/// <summary>
/// Reads each exported configuration's captcha secret in the source for "Copy secrets", as the caller. A new
/// configuration needs no secret: the service creates one without it.
/// </summary>
public sealed class CaptchaSecretReader(ICaptchaConfigService captcha, ICaptchaV3ConfigService v3, ISecretService secrets) : ITransferSecretReader
{
    public string Area => CaptchaTransferArea.Name;

    public async Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> ReadAsync(IReadOnlyList<JsonObject> items, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(items);
        var here = (await captcha.GetListAsync(ct).ConfigureAwait(false))
            .Where(c => !CaptchaTransferItems.IsV3(c.Provider))
            .OrderBy(c => c.Id, StringComparer.Ordinal)
            .ToList();
        var v3SecretId = items.Any(i => CaptchaTransferItems.IsV3(CaptchaTransferItems.KeyOfItem(i)))
            ? (await v3.GetAsync(ct).ConfigureAwait(false))?.SecretId
            : null;
        var result = new List<IReadOnlyDictionary<string, string>>(items.Count);
        foreach (var item in items)
        {
            var key = CaptchaTransferItems.KeyOfItem(item);
            var secretId = CaptchaTransferItems.IsV3(key) ? v3SecretId : Find(here, key)?.SecretId;
            var value = await TransferSecretValue.ReadAsync(secrets, secretId, ct).ConfigureAwait(false);
            result.Add(value is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal) { [CaptchaTransferArea.SecretField] = value });
        }

        return result;
    }

    public bool NeedsSecretToCreate(JsonObject item) => false;

    private static CaptchaConfigResult? Find(List<CaptchaConfigResult> here, string? key) =>
        key is null ? null : here.Find(c => string.Equals(c.Provider?.Trim(), key, StringComparison.OrdinalIgnoreCase));
}

public static class CaptchaTransferServiceCollectionExtensions
{
    /// <summary>
    /// The CAPTCHA transfer area and its secret reader (Api and the os worker part). The captcha service and what it
    /// needs are added only when not there yet: the Api has them from <c>AddConfigurationServices</c>.
    /// </summary>
    public static IServiceCollection AddCaptchaTransfer(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddBlocksSecrets();
        services.TryAddSingleton<IKeyValueStore, MongoKeyValueStore>();
        services.TryAddSingleton<IValidator<SaveCaptchaConfigRequest>, CaptchaConfigValidator>();
        services.AddCaptchaApiRuleGuard();
        services.TryAddScoped<ICaptchaConfigService, CaptchaConfigService>();
        services.TryAddScoped<ICaptchaV3ConfigService, CaptchaV3ConfigService>();
        services.AddTransferSecretReader<CaptchaSecretReader>();
        return services.AddNameKeyTransfer<CaptchaTransferArea, CaptchaTransferItems>();
    }
}
