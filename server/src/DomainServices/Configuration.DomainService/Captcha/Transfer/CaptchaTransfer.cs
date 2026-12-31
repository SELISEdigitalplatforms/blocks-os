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
/// are written in the order blocks-iam reads them (by id), so a create keeps which enabled one comes first.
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
public sealed class CaptchaTransferItems(ICaptchaConfigService captcha) : TransferItems
{
    public override string Area => CaptchaTransferArea.Name;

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
        return (await SaveAsync(RequestOf(item), ct).ConfigureAwait(false)).Id;
    }

    public override async Task UpdateAsync(TransferExisting existing, JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(item);
        var request = RequestOf(item);
        request.Id = existing.Id;
        await SaveAsync(request, ct).ConfigureAwait(false);
    }

    /// <summary>Saves through the service; a refused save names its field.</summary>
    private async Task<CaptchaConfigResult> SaveAsync(SaveCaptchaConfigRequest request, CancellationToken ct)
    {
        try
        {
            return await captcha.SaveAsync(request, ct).ConfigureAwait(false);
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
                "VALIDATION_FAILED" => Invalid("provider"),
                _ => Invalid(CaptchaTransferArea.SecretField),
            };
        }
    }

    /// <summary>The file's configuration; an empty secret keeps the one here on an update.</summary>
    private static SaveCaptchaConfigRequest RequestOf(JsonObject item) => new()
    {
        Provider = KeyOfItem(item) ?? string.Empty,
        IsEnable = item["isEnable"] is JsonValue value && value.TryGetValue<bool>(out var enabled) && enabled,
        CaptchaKey = Text(item, "captchaKey") ?? string.Empty,
        CaptchaGenerator = Text(item, "captchaGenerator") ?? string.Empty,
        CaptchaSecret = Text(item, CaptchaTransferArea.SecretField),
    };

    internal static string? KeyOfItem(JsonObject item) => Text(item, "provider")?.Trim();

    /// <summary>Every configuration here, as the file carries it, in the order blocks-iam reads them (by id).</summary>
    private async Task<List<TransferExisting>> HereAsync(CancellationToken ct) =>
        [.. (await captcha.GetListAsync(ct).ConfigureAwait(false))
            .Where(c => !string.IsNullOrWhiteSpace(c.Id) && !string.IsNullOrWhiteSpace(c.Provider))
            .OrderBy(c => c.Id, StringComparer.Ordinal)
            .Select(c => new TransferExisting(c.Id, c.Provider.Trim(), ItemOf(c)))];

    /// <summary>Provider, switch, site key and generator; never the secret id or its status.</summary>
    internal static JsonObject ItemOf(CaptchaConfigResult config) => new()
    {
        ["provider"] = config.Provider,
        ["isEnable"] = config.IsEnable,
        ["captchaKey"] = config.CaptchaKey,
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
public sealed class CaptchaSecretReader(ICaptchaConfigService captcha, ISecretService secrets) : ITransferSecretReader
{
    public string Area => CaptchaTransferArea.Name;

    public async Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> ReadAsync(IReadOnlyList<JsonObject> items, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(items);
        var here = (await captcha.GetListAsync(ct).ConfigureAwait(false)).OrderBy(c => c.Id, StringComparer.Ordinal).ToList();
        var result = new List<IReadOnlyDictionary<string, string>>(items.Count);
        foreach (var item in items)
        {
            var key = CaptchaTransferItems.KeyOfItem(item);
            var config = key is null ? null : here.Find(c => string.Equals(c.Provider?.Trim(), key, StringComparison.OrdinalIgnoreCase));
            var value = await TransferSecretValue.ReadAsync(secrets, config?.SecretId, ct).ConfigureAwait(false);
            result.Add(value is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal) { [CaptchaTransferArea.SecretField] = value });
        }

        return result;
    }

    public bool NeedsSecretToCreate(JsonObject item) => false;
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
        services.AddTransferSecretReader<CaptchaSecretReader>();
        return services.AddNameKeyTransfer<CaptchaTransferArea, CaptchaTransferItems>();
    }
}
