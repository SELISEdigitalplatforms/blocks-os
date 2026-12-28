using Blocks.Genesis;
using Identifier.DomainService.Access.History;
using Identifier.DomainService.Entities;

namespace Identifier.DomainService.Access.Services
{
    /// <summary>
    /// The access history (SPEC38): the entry an access save writes, and the owner's list of entries.
    /// </summary>
    public partial class ProjectAccessService
    {
        public async Task<GetProjectAccessHistoryResponse> GetHistoryAsync(GetProjectAccessHistoryRequest request, CancellationToken cancellationToken = default)
        {
            if (request is null || string.IsNullOrWhiteSpace(request.ProjectGroupId))
            {
                return Invalid<GetProjectAccessHistoryResponse>("property_missing", "ProjectGroupId is required.");
            }

            var searchField = string.IsNullOrWhiteSpace(request.SearchField)
                ? ProjectAccessHistoryLimits.SearchByName
                : request.SearchField.Trim().ToLowerInvariant();
            if (searchField is not (ProjectAccessHistoryLimits.SearchByName or ProjectAccessHistoryLimits.SearchByEmail))
            {
                return Invalid<GetProjectAccessHistoryResponse>("invalid_filter", $"Unknown searchField: {request.SearchField}");
            }

            var kinds = Distinct(request.Changes);
            var unknownKinds = kinds.Where(kind => !ProjectAccessChangeKinds.All.Contains(kind)).ToList();
            if (unknownKinds.Count > 0)
            {
                return Invalid<GetProjectAccessHistoryResponse>("invalid_filter", $"Unknown change: {string.Join(", ", unknownKinds)}");
            }

            var context = await ResolveAsync(request.ProjectGroupId, cancellationToken).ConfigureAwait(false);
            if (context.TenantIds.Count == 0)
            {
                return Invalid<GetProjectAccessHistoryResponse>("invalid_group_id", "The given groupId is invalid.");
            }

            var search = request.Search?.Trim();
            var query = new ProjectAccessAuditQuery
            {
                TenantGroupId = request.ProjectGroupId,
                Page = Math.Max(0, request.Page),
                PageSize = request.PageSize < 1
                    ? ProjectAccessHistoryLimits.DefaultPageSize
                    : Math.Min(request.PageSize, ProjectAccessHistoryLimits.MaxPageSize),
                UserId = string.IsNullOrWhiteSpace(request.UserId) ? null : request.UserId.Trim(),
                Search = search is { Length: >= ProjectAccessHistoryLimits.MinSearchLength } ? search : null,
                SearchField = searchField,
                Environments = Distinct(request.Environments),
                Kinds = kinds,
            };

            var (entries, totalCount) = await _peopleRepository.GetAccessAuditsAsync(query, cancellationToken).ConfigureAwait(false);
            var people = entries.Select(entry => entry.UserId).Distinct(StringComparer.Ordinal).ToList();
            var inProject = people.Count == 0
                ? []
                : (await _peopleRepository.GetMemberUserIdsAsync(context.TenantIds, people, cancellationToken).ConfigureAwait(false))
                    .ToHashSet(StringComparer.Ordinal);

            return new GetProjectAccessHistoryResponse
            {
                IsSuccess = true,
                TotalCount = totalCount,
                Changes = [.. entries.Select(entry => ToHistoryEntry(entry, inProject.Contains(entry.UserId)))],
            };
        }

        /// <summary>
        /// Writes one <c>AccessChanged</c> entry for a save (§6.2): only environments whose list really changed (compared
        /// without order), the project menus when they changed, and nothing when nothing changed.
        /// </summary>
        private async Task RecordAccessChangeAsync(string projectGroupId, string userId, List<ProjectPeople> rows,
            List<string>? project, Dictionary<string, List<string>> grants)
        {
            if (_accessHistory is null || rows.Count == 0) return;

            var environments = new List<ProjectAccessAuditEnvironment>();
            var sensitive = false;
            IReadOnlySet<string>? warned = null;
            foreach (var row in rows)
            {
                if (!grants.TryGetValue(row.TenantId, out var after) || ProjectAccessAuditRules.SameGrants(row.FeatureGrants, after))
                {
                    continue;
                }

                environments.Add(new ProjectAccessAuditEnvironment
                {
                    TenantId = row.TenantId,
                    Before = ProjectAccessAuditRules.Copy(row.FeatureGrants),
                    After = [.. after],
                });
                warned ??= await WarnedOperationsAsync();
                sensitive |= ProjectAccessAuditRules.NewlySensitive(row.FeatureGrants, after, warned);
            }

            ProjectAccessAuditProject? projectChange = null;
            if (project is not null)
            {
                var before = Union(rows).OrderBy(policy => policy, StringComparer.Ordinal).ToList();
                if (!ProjectAccessAuditRules.SameGrants(before, project))
                {
                    projectChange = new ProjectAccessAuditProject { Before = before, After = [.. project] };
                }
            }

            if (environments.Count == 0 && projectChange is null) return;

            var changedBy = BlocksContext.GetContext()?.UserId;
            await _accessHistory.RecordAsync(
            [
                new ProjectAccessAudit
                {
                    TenantGroupId = projectGroupId,
                    Kind = ProjectAccessChangeKinds.AccessChanged,
                    UserId = userId,
                    Email = rows.Select(row => row.Email).FirstOrDefault(email => !string.IsNullOrWhiteSpace(email)),
                    ChangedBy = string.IsNullOrWhiteSpace(changedBy) ? null : new ProjectAccessAuditPerson { UserId = changedBy },
                    Environments = environments,
                    Project = projectChange,
                    Sensitive = sensitive,
                }
            ]);
        }

        /// <summary>
        /// Every <c>feature::operation</c> with a warning in the list documents. The list is already read for the save;
        /// an unreadable list gives none, which leaves only a whole environment counted as sensitive.
        /// </summary>
        private async Task<IReadOnlySet<string>> WarnedOperationsAsync() =>
            (await GetFeatureGuardsAsync(CancellationToken.None).ConfigureAwait(false))
                .SelectMany(feature => (feature.Operations ?? [])
                    .Where(operation => operation is not null && !string.IsNullOrWhiteSpace(operation.Id) && !string.IsNullOrWhiteSpace(operation.Warn))
                    .Select(operation => ProjectAccessCatalog.Policy(feature.Id, operation.Id)))
                .ToHashSet(StringComparer.Ordinal);

        private static List<string> Distinct(IEnumerable<string?>? values) =>
            [.. (values ?? [])
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value!.Trim())
                .Distinct(StringComparer.Ordinal)];

        private static ProjectAccessHistoryEntry ToHistoryEntry(ProjectAccessAudit entry, bool inProject) => new()
        {
            ItemId = entry.ItemId,
            Kind = entry.Kind,
            CreatedDate = DateTime.SpecifyKind(entry.CreatedDate, DateTimeKind.Utc),
            Person = new ProjectAccessHistoryPerson { UserId = entry.UserId, Name = entry.Name, Email = entry.Email, InProject = inProject },
            ChangedBy = entry.ChangedBy is null
                ? null
                : new ProjectAccessHistoryChangedBy { UserId = entry.ChangedBy.UserId, Name = entry.ChangedBy.Name, Email = entry.ChangedBy.Email },
            Environments = [.. (entry.Environments ?? []).Select(environment => new ProjectAccessHistoryEnvironment
            {
                TenantId = environment.TenantId,
                Name = environment.Name,
                Before = environment.Before,
                After = environment.After,
            })],
            Project = entry.Project is null
                ? null
                : new ProjectAccessHistoryProject { Before = entry.Project.Before ?? [], After = entry.Project.After ?? [] },
            Sensitive = entry.Sensitive,
            AlreadyMember = entry.AlreadyMember,
            StillMember = entry.StillMember,
        };
    }
}
