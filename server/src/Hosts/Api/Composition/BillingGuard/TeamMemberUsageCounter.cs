using Blocks.Billing;
using Blocks.Genesis;
using Identifier.DomainService.People;
using Identifier.DomainService.Projects;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Api.Composition.BillingGuard;

/// <summary>
/// The people working on a project, for <see cref="BillingOperations.MemberAdd"/> (billing's rule counts them against the plan's
/// <c>members</c>): everyone in the project's team once, however many environments they have, with the owner and the invitations not yet
/// accepted. The users of the project's own applications are not in the team. The action adds the invited addresses (or the new owner)
/// that are not in the team yet; when all are, it adds nothing and is not checked.
/// </summary>
internal sealed class TeamMemberUsageCounter(IPeopleRepository people, IProjectRepository projects) : IBillingUsageCounter
{
    public string Operation => BillingOperations.MemberAdd;

    public async Task<BillingUsageCount> CountAsync(ActionExecutingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (groupId, emails) = Requested(context);
        if (string.IsNullOrWhiteSpace(groupId)) return BillingUsageCount.NotCounted;
        if (emails.Count == 0) return BillingUsageCount.Nothing;

        var environments = await projects.GetProjectIdsByGroupId(groupId).ConfigureAwait(false);
        // Not a project: the action itself refuses it.
        if (environments is not { Count: > 0 }) return BillingUsageCount.Nothing;

        var team = await people.GetTeamAsync(environments).ConfigureAwait(false);
        emails.ExceptWith(team.Select(p => Normalize(p.Email)));
        if (emails.Count == 0) return BillingUsageCount.Nothing;

        var members = team
            .Select(p => string.IsNullOrWhiteSpace(p.UserId) ? Normalize(p.Email) : p.UserId)
            .Where(id => id.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Count();
        return new BillingUsageCount(members, Adds: emails.Count);
    }

    /// <summary>The project and the addresses the request would add; like the invitation itself, without the caller and without entries that name no environment.</summary>
    private static (string? GroupId, HashSet<string> Emails) Requested(ActionExecutingContext context)
    {
        foreach (var argument in context.ActionArguments.Values)
        {
            switch (argument)
            {
                case InviteRequest invite:
                    var invited = (invite.Invitations ?? []).Where(i => i.Value is { Count: > 0 }).Select(i => i.Key);
                    return (invite.GroupId, Addresses([.. invited]));
                case TransferOwnershipRequest transfer:
                    return (transfer.TenantGroupId, Addresses([transfer.TransferToUserEmail]));
            }
        }

        return (null, []);
    }

    private static HashSet<string> Addresses(IReadOnlyCollection<string?> emails)
    {
        var addresses = emails.Select(Normalize).Where(e => e.Length > 0).ToHashSet(StringComparer.Ordinal);
        addresses.Remove(Normalize(BlocksContext.GetContext()?.UserName));
        return addresses;
    }

    private static string Normalize(string? email) => (email ?? string.Empty).Trim().ToLowerInvariant();
}
