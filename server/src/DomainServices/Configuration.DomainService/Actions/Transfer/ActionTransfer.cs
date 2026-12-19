using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Configuration.DomainService.Actions.Transfer;

/// <summary>
/// The project's action switches (story #258, build order 5). An action is found by its name, in any project. Switching
/// on a target of an action makes its entry here, so a ticked row may create as well as update. Only actions of the
/// root catalog and function actions already registered here can be switched.
/// </summary>
public sealed class ActionTransferArea : TransferArea
{
    public const string Name = "actions";

    public override string Area => Name;

    public override string Format => "blocks.os.actions";

    public override int FormatVersion => 1;

    public override TransferKeyKind KeyKind => TransferKeyKind.Name;

    public override string? StorageFolder => "Actions";

    public override string JobQueue => Shared.Utilities.Constants.DataTransferQueue;
}

/// <summary>The item logic of <see cref="ActionTransferArea"/>: one action with its three switches. Its id is its name.</summary>
public sealed class ActionTransferItems(IActionsService actions) : TransferItems
{
    private static readonly string[] _targets = ["workflow", "function", "webhook"];

    private IReadOnlyList<ActionView>? _views;

    public override string Area => ActionTransferArea.Name;

    /// <summary>The service finds an action by its exact name.</summary>
    public override StringComparer KeyComparer => StringComparer.Ordinal;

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
        return Text(item, "name");
    }

    public override async Task<IReadOnlyList<TransferExisting>> FindAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var wanted = keys.ToHashSet(KeyComparer);
        return [.. (await HereAsync(ct).ConfigureAwait(false)).Where(e => wanted.Contains(e.Key))];
    }

    /// <summary>A new action must be in the catalog here (a function action must be registered here).</summary>
    public override async Task CheckAsync(IReadOnlyList<TransferItemReview> items, CancellationToken ct)
    {
        var known = (await ViewsAsync(ct).ConfigureAwait(false)).Select(v => v.Name).ToHashSet(KeyComparer);
        foreach (var review in items.Where(r => !r.IsBlocked && r.Existing is null && !known.Contains(r.Key!)))
        {
            review.Block(DataTransferCodes.ReferenceMissing, new Dictionary<string, JsonNode?> { ["kind"] = "action", ["name"] = review.Key });
        }
    }

    public override async Task<string> CreateAsync(JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        await SwitchAsync(item, null, ct).ConfigureAwait(false);
        return KeyOf(item)!;
    }

    public override Task UpdateAsync(TransferExisting existing, JsonObject item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(item);
        return SwitchAsync(item, existing.Item, ct);
    }

    /// <summary>Sets each switch that differs from the file; a switch the file does not have is off.</summary>
    private async Task SwitchAsync(JsonObject item, JsonObject? current, CancellationToken ct)
    {
        var name = KeyOf(item)!;
        foreach (var target in _targets)
        {
            var enabled = Flag(item, target);
            if (enabled == (current is not null && Flag(current, target))) continue;

            var answer = await actions.UpdateAsync(new UpdateActionRequest { Name = name, Target = target, Enabled = enabled }, ct).ConfigureAwait(false);
            if (answer.IsOk) continue;
            throw answer.ErrorCode is ActionErrorCodes.ActionNotFound or ActionErrorCodes.ActionsNotSeeded ? Missing("action", name) : Invalid(target);
        }
    }

    /// <summary>The actions that have an entry here: a switch on, or a function action (kept when all are off).</summary>
    private async Task<List<TransferExisting>> HereAsync(CancellationToken ct) =>
        [.. (await ViewsAsync(ct).ConfigureAwait(false))
            .Where(v => v.Workflow || v.Function || v.Webhook || v.Name.StartsWith(ActionsService.FunctionActionPrefix, StringComparison.Ordinal))
            .Select(v => new TransferExisting(v.Name, v.Name, ItemOf(v)))];

    private async Task<IReadOnlyList<ActionView>> ViewsAsync(CancellationToken ct) =>
        _views ??= [.. (await actions.GetsAsync(ct).ConfigureAwait(false)).Where(v => !string.IsNullOrWhiteSpace(v.Name))];

    internal static JsonObject ItemOf(ActionView view) => new()
    {
        ["name"] = view.Name,
        ["workflow"] = view.Workflow,
        ["function"] = view.Function,
        ["webhook"] = view.Webhook,
    };

    private static bool Flag(JsonObject item, string field) =>
        item[field] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;

    private static string? Text(JsonObject item, string field) =>
        item[field] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;
}

public static class ActionTransferServiceCollectionExtensions
{
    /// <summary>
    /// The action transfer area (Api and the os worker part). The actions service and its repository are added only
    /// when not there yet: both hosts have them from <c>AddActionsAndWebhooks</c>.
    /// </summary>
    public static IServiceCollection AddActionTransfer(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IActionsRepository, ActionsRepository>();
        services.TryAddSingleton<IActionsService, ActionsService>();
        return services.AddNameKeyTransfer<ActionTransferArea, ActionTransferItems>();
    }
}
