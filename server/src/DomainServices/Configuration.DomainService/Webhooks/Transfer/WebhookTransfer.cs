using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Migration;
using Blocks.Secrets;
using Configuration.DomainService.Actions;
using Configuration.DomainService.Shared.Secrets;
using Configuration.DomainService.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Configuration.DomainService.Webhooks.Transfer;

/// <summary>
/// The project's webhooks (story #258, build order 6). Found by name (any case, as the service keeps names unique), in
/// any project; ticked rows are created or updated. The signing secret is never exported: it may be typed per row, a
/// new webhook needs one, and an update without one keeps the secret here. A new webhook is imported inactive; an update
/// keeps whether it is active. Actions travel by name and must have their webhook switch on here.
/// </summary>
public sealed class WebhookTransferArea : TransferArea
{
    public const string Name = "webhooks";

    public const string SecretField = "secret";

    public override string Area => Name;

    public override string Format => "blocks.os.webhooks";

    public override int FormatVersion => 1;

    public override TransferKeyKind KeyKind => TransferKeyKind.Name;

    public override string? StorageFolder => "Webhooks";

    public override string JobQueue => Shared.Utilities.Constants.DataTransferQueue;

    public override IReadOnlyCollection<string> SecretFields => [SecretField];
}

/// <summary>The item logic of <see cref="WebhookTransferArea"/>: one webhook with its address and action names.</summary>
public sealed class WebhookTransferItems(IWebhookService webhooks, IActionsService actions) : TransferItems
{
    public override string Area => WebhookTransferArea.Name;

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

    /// <summary>
    /// Each action must have its webhook switch on here, as the service checks; one the webhook here already has is
    /// allowed too.
    /// </summary>
    public override async Task CheckAsync(IReadOnlyList<TransferItemReview> items, CancellationToken ct)
    {
        var switchedOn = (await actions.GetsAsync(ct).ConfigureAwait(false)).Where(a => a.Webhook).Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var review in items.Where(r => !r.IsBlocked))
        {
            var known = new HashSet<string>(switchedOn, StringComparer.Ordinal);
            if (review.Existing is { } existing) known.UnionWith(Texts(existing.Item["actions"]));
            if (Texts(review.Item["actions"]).FirstOrDefault(a => !known.Contains(a)) is { } name)
            {
                review.Block(DataTransferCodes.ReferenceMissing, new Dictionary<string, JsonNode?> { ["kind"] = "action", ["name"] = name });
            }
        }
    }

    public override async Task<string> CreateAsync(JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        var request = RequestOf(item);
        request.IsActive = false;
        return Saved(await webhooks.SaveAsync(request, ct).ConfigureAwait(false)).Id;
    }

    public override async Task UpdateAsync(TransferExisting existing, JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(item);
        var stored = Saved(await webhooks.GetAsync(existing.Id, ct).ConfigureAwait(false));
        var request = RequestOf(item);
        request.Id = existing.Id;
        request.IsActive = stored.IsActive;
        Saved(await webhooks.SaveAsync(request, ct).ConfigureAwait(false));
    }

    /// <summary>The file's webhook; an empty secret keeps the one here on an update.</summary>
    private static SaveWebhookRequest RequestOf(JsonObject item) => new()
    {
        Name = KeyOfItem(item) ?? string.Empty,
        Url = Text(item, "url")?.Trim() ?? string.Empty,
        Secret = Text(item, WebhookTransferArea.SecretField),
        Actions = Texts(item["actions"]),
    };

    internal static string? KeyOfItem(JsonObject item) => Text(item, "name")?.Trim();

    private static WebhookView Saved(ServiceOutcome<WebhookView> answer) =>
        answer is { IsOk: true, Value: { } view } ? view : throw ErrorOf(answer.ErrorCode);

    private static DataTransferException ErrorOf(string? code) => code switch
    {
        WebhookErrorCodes.WebhookNotFound => new DataTransferException(DataTransferCodes.TargetChanged, Microsoft.AspNetCore.Http.StatusCodes.Status400BadRequest),
        WebhookErrorCodes.UrlNotAllowed => Invalid("url"),
        WebhookErrorCodes.SecretRequired or WebhookErrorCodes.SecretInvalid => Invalid(WebhookTransferArea.SecretField),
        WebhookErrorCodes.ActionsRequired or WebhookErrorCodes.ActionNotFound => Invalid("actions"),
        _ => Invalid("name"),
    };

    /// <summary>Every webhook here, as the file carries it.</summary>
    private async Task<List<TransferExisting>> HereAsync(CancellationToken ct) =>
        [.. (await webhooks.GetsAsync(ct).ConfigureAwait(false))
            .Where(w => !string.IsNullOrWhiteSpace(w.Id) && !string.IsNullOrWhiteSpace(w.Name))
            .Select(w => new TransferExisting(w.Id, w.Name.Trim(), ItemOf(w)))];

    /// <summary>Name, address and action names; never the secret, the active state or delivery state.</summary>
    internal static JsonObject ItemOf(WebhookView webhook) => new()
    {
        ["name"] = webhook.Name,
        ["url"] = webhook.Url,
        ["actions"] = new JsonArray([.. (webhook.Actions ?? []).Select(a => (JsonNode)a)]),
    };

    private static List<string> Texts(JsonNode? node) =>
        [.. (node as JsonArray ?? []).OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var text) ? text.Trim() : null).OfType<string>().Where(t => t.Length > 0)];

    /// <summary>Text as the file has it; null when blank.</summary>
    private static string? Text(JsonObject item, string field) =>
        item[field] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;
}

/// <summary>
/// Reads each exported webhook's signing secret in the source for "Copy secrets", as the caller. A new webhook can't be
/// created without one (the service requires it).
/// </summary>
public sealed class WebhookSecretReader(IWebhookRepository webhooks, ISecretService secrets) : ITransferSecretReader
{
    public string Area => WebhookTransferArea.Name;

    public async Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> ReadAsync(IReadOnlyList<JsonObject> items, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(items);
        var here = await webhooks.GetAllAsync(ct).ConfigureAwait(false);
        var result = new List<IReadOnlyDictionary<string, string>>(items.Count);
        foreach (var item in items)
        {
            var key = WebhookTransferItems.KeyOfItem(item);
            var entry = key is null ? null : here.FirstOrDefault(w => string.Equals(w.Name?.Trim(), key, StringComparison.OrdinalIgnoreCase));
            var value = await TransferSecretValue.ReadAsync(secrets, entry?.SecretRef, ct).ConfigureAwait(false);
            result.Add(value is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal) { [WebhookTransferArea.SecretField] = value });
        }

        return result;
    }

    public bool NeedsSecretToCreate(JsonObject item) => true;
}

public static class WebhookTransferServiceCollectionExtensions
{
    /// <summary>
    /// The webhook transfer area and its secret reader (Api and the os worker part). The webhook service and what it
    /// needs are added only when not there yet: both hosts have them from <c>AddActionsAndWebhooks</c>.
    /// </summary>
    public static IServiceCollection AddWebhookTransfer(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IActionsRepository, ActionsRepository>();
        services.TryAddSingleton<IActionsService, ActionsService>();
        services.TryAddSingleton<IWebhookRepository, WebhookRepository>();
        services.TryAddSingleton<IWebhookSecretStore, WebhookSecretStore>();
        services.TryAddSingleton<IWebhookDnsResolver, SystemDnsResolver>();
        services.TryAddSingleton<IWebhookAddressGuard, WebhookAddressGuard>();
        services.TryAddSingleton<IWebhookService, WebhookService>();
        services.AddBlocksSecrets();
        services.AddTransferSecretReader<WebhookSecretReader>();
        return services.AddNameKeyTransfer<WebhookTransferArea, WebhookTransferItems>();
    }
}
