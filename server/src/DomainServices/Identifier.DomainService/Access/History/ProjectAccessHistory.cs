using Blocks.Genesis;
using Blocks.Genesis.Entities.Iam;
using Identifier.DomainService.People;
using Identifier.DomainService.Shared.Utilities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Identifier.DomainService.Access.History
{
    /// <summary>Writes the access history (SPEC38 §6.2).</summary>
    public interface IProjectAccessHistory
    {
        /// <summary>
        /// Adds the names of the people (as they are now) and of the environments, and writes every entry in one insert.
        /// Called after the change it records. Never throws and never uses the request's cancellation: a failure is one
        /// logged error, and the change stays (D3).
        /// </summary>
        Task RecordAsync(IReadOnlyCollection<ProjectAccessAudit> entries);
    }

    public sealed class ProjectAccessHistory : IProjectAccessHistory
    {
        private readonly IPeopleRepository _peopleRepository;
        private readonly ITenants? _tenants;
        private readonly TimeProvider _timeProvider;
        private readonly ILogger _logger;

        public ProjectAccessHistory(IPeopleRepository peopleRepository,
                                    ITenants? tenants = null,
                                    ILogger<ProjectAccessHistory>? logger = null,
                                    TimeProvider? timeProvider = null)
        {
            _peopleRepository = peopleRepository;
            _tenants = tenants;
            _timeProvider = timeProvider ?? TimeProvider.System;
            _logger = logger ?? (ILogger)NullLogger.Instance;
        }

        public async Task RecordAsync(IReadOnlyCollection<ProjectAccessAudit> entries)
        {
            var list = (entries ?? []).Where(entry => entry is not null).ToList();
            if (list.Count == 0) return;

            try
            {
                var now = _timeProvider.GetUtcNow().UtcDateTime;
                var users = await UsersByIdAsync(list);
                foreach (var entry in list)
                {
                    Complete(entry, now, users);
                }

                await _peopleRepository.InsertAccessAuditsAsync(list);
            }
            catch (Exception ex)
            {
                // No names, addresses or grants in the log (§6.2): the project, the people's ids and the kind only.
                _logger.LogError(ex, "The access history could not be written for project {ProjectGroupId}, person {UserId}, kind {Kind}",
                    LogValue.Clean(string.Join(",", list.Select(entry => entry.TenantGroupId).Distinct(StringComparer.Ordinal))),
                    LogValue.Clean(string.Join(",", list.Select(entry => entry.UserId))),
                    string.Join(",", list.Select(entry => entry.Kind).Distinct(StringComparer.Ordinal)));
            }
        }

        /// <summary>One read for the people of every entry and everyone who made a change. Names are optional.</summary>
        private async Task<Dictionary<string, User>> UsersByIdAsync(List<ProjectAccessAudit> entries)
        {
            var ids = entries
                .SelectMany(entry => new[] { entry.UserId, entry.ChangedBy?.UserId })
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id!)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (ids.Count == 0) return [];

            try
            {
                var users = await _peopleRepository.GetRootUsersByIdsAsync(ids) ?? [];
                return users
                    .Where(user => user is not null && !string.IsNullOrWhiteSpace(user.ItemId))
                    .GroupBy(user => user.ItemId, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "The names for the access history could not be read; the entries are written without them");
                return [];
            }
        }

        private void Complete(ProjectAccessAudit entry, DateTime now, Dictionary<string, User> users)
        {
            if (string.IsNullOrWhiteSpace(entry.ItemId)) entry.ItemId = Guid.NewGuid().ToString();
            entry.CreatedDate = now;

            if (users.TryGetValue(entry.UserId, out var person))
            {
                entry.Name ??= NameOf(person);
                entry.Email ??= person.Email;
            }

            if (entry.ChangedBy is { } changedBy && users.TryGetValue(changedBy.UserId, out var author))
            {
                changedBy.Name ??= NameOf(author);
                changedBy.Email ??= author.Email;
            }

            foreach (var environment in entry.Environments)
            {
                environment.Name ??= _tenants?.GetTenantByID(environment.TenantId)?.Environment;
            }
        }

        private static string? NameOf(User user)
        {
            var name = $"{user.FirstName} {user.LastName}".Trim();
            return name.Length == 0 ? null : name;
        }
    }

    /// <summary>The comparison rules of §6.2, shared by every writer.</summary>
    public static class ProjectAccessAuditRules
    {
        /// <summary>Two grant lists hold the same values, whatever their order; <c>null</c> is empty.</summary>
        public static bool SameGrants(IEnumerable<string>? left, IEnumerable<string>? right) =>
            ToSet(left).SetEquals(ToSet(right));

        /// <summary>
        /// A row's <c>FeatureGrants</c> as stored in an entry: a copy, <c>null</c> when the row holds none (the field is
        /// absent). An empty list stays empty, so "starts with no menus" can be told apart from a row without the field.
        /// </summary>
        public static List<string>? Copy(IEnumerable<string>? grants) => grants is null ? null : [.. grants];

        public static bool IsFull(IEnumerable<string>? grants) =>
            grants?.Contains(MemberAccess.AllOperations, StringComparer.Ordinal) == true;

        /// <summary>
        /// Something sensitive is newly given in one environment: the list newly became <c>["*"]</c>, or an operation
        /// with a warning was added. Nothing is newly given when the list was already <c>["*"]</c>.
        /// </summary>
        public static bool NewlySensitive(IEnumerable<string>? before, IEnumerable<string>? after, IReadOnlySet<string> warnedOperations)
        {
            if (IsFull(before)) return false;
            if (IsFull(after)) return true;

            var held = ToSet(before);
            return (after ?? []).Any(grant => !held.Contains(grant) && warnedOperations.Contains(grant));
        }

        private static HashSet<string> ToSet(IEnumerable<string>? grants) =>
            (grants ?? []).Where(grant => !string.IsNullOrWhiteSpace(grant)).ToHashSet(StringComparer.Ordinal);
    }
}
