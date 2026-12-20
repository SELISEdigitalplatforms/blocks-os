using Blocks.Genesis;
using Configuration.DomainService.Shared.Secrets;
using Configuration.DomainService.Shared.Services;
using Microsoft.Extensions.Logging;

namespace Configuration.DomainService.Actions;

/// <summary>Rules of the Actions page: list the root catalog with the tenant's flags and switch one target of one action.</summary>
public interface IActionsService
{
    /// <summary>Every catalog action with the tenant's flags; empty when the catalog is not seeded.</summary>
    Task<IReadOnlyList<ActionView>> GetsAsync(CancellationToken cancellationToken);

    Task<ServiceOutcome<bool>> UpdateAsync(UpdateActionRequest request, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IActionsService"/>
public sealed class ActionsService : IActionsService
{
    private readonly IActionsRepository _repository;
    private readonly ILogger<ActionsService> _logger;

    public ActionsService(IActionsRepository repository, ILogger<ActionsService> logger)
    {
        _repository = repository;
        _logger = logger;
    }

    /// <summary>
    /// Prefix of function actions: the tenant's own functions declare them and blocks-functions registers them at
    /// deploy (key <c>actions:fn.*</c>, service <c>function</c>). They are not in the root catalog.
    /// </summary>
    public const string FunctionActionPrefix = "fn.";

    public async Task<IReadOnlyList<ActionView>> GetsAsync(CancellationToken cancellationToken)
    {
        var catalog = await _repository.GetCatalogAsync(cancellationToken);
        var entries = (await _repository.GetAllAsync(cancellationToken))
            .Where(d => d is not null && !string.IsNullOrEmpty(d.Name))
            .GroupBy(d => d.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var blocks = (catalog ?? []).Where(d => d is not null).Select(d => ViewOf(d, entries.GetValueOrDefault(d.Name)));
        // Function actions come from the tenant's own entries (label, payload and flags as stored).
        var functions = entries.Values
            .Where(d => IsFunctionAction(d.Name))
            .OrderBy(d => d.Name, StringComparer.Ordinal)
            .Select(ActionView.From);
        return [.. blocks, .. functions];
    }

    private static bool IsFunctionAction(string? name) => name is not null && name.StartsWith(FunctionActionPrefix, StringComparison.Ordinal);

    // Label, service and payload come from the catalog; only the flags come from the tenant's item.
    private static ActionView ViewOf(ActionDefinition catalogEntry, ActionDefinition? tenantEntry) =>
        ActionView.From(catalogEntry) with
        {
            Workflow = tenantEntry?.Workflow ?? false,
            Function = tenantEntry?.Function ?? false,
            Webhook = tenantEntry?.Webhook ?? false
        };

    public Task<ServiceOutcome<bool>> UpdateAsync(UpdateActionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return UpdateCoreAsync(request, cancellationToken);
    }

    private async Task<ServiceOutcome<bool>> UpdateCoreAsync(UpdateActionRequest request, CancellationToken cancellationToken)
    {
        var flagField = ActionTargets.FlagField(request.Target);
        if (flagField is null)
        {
            return ServiceOutcome<bool>.BadRequest(ActionErrorCodes.InvalidTarget);
        }

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return ServiceOutcome<bool>.BadRequest(ActionErrorCodes.ActionNotFound);
        }

        ActionDefinition? source;
        if (IsFunctionAction(request.Name))
        {
            // Only switches of a function action the tenant's deploy registered; never a new one from here.
            source = await _repository.GetAsync(request.Name, cancellationToken);
        }
        else
        {
            var catalog = await _repository.GetCatalogAsync(cancellationToken);
            if (catalog is null)
            {
                return ServiceOutcome<bool>.BadRequest(ActionErrorCodes.ActionsNotSeeded);
            }

            source = catalog.Find(d => d is not null && string.Equals(d.Name, request.Name, StringComparison.Ordinal));
        }

        if (source is null)
        {
            return ServiceOutcome<bool>.BadRequest(ActionErrorCodes.ActionNotFound);
        }

        if (request.Enabled)
        {
            await _repository.EnableAsync(source, flagField, cancellationToken);
        }
        else
        {
            // A function action stays when every switch is off, so the next deploy keeps the admin's choice.
            await _repository.DisableAsync(source.Name, flagField, keepWhenAllOff: IsFunctionAction(source.Name), cancellationToken);
        }

        _logger.LogInformation("Action {Action} target {Target} set to {Enabled}", LogSafe.Value(request.Name), flagField, request.Enabled);
        return ServiceOutcome<bool>.Ok(true);
    }
}
