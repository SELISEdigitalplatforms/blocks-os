using Blocks.DataTransfer.Contracts;

namespace Workflow.DomainService.Transfer
{
    /// <summary>
    /// What a workflow import checks in the target project (spec #284 6.6), always for the context tenant: existence and
    /// picker options only, never a stored value or secret. Batched: one call per kind for all items. Each <c>Existing*</c>
    /// method answers the subset of the given values that exist. The adapter lives in the Api composition (shared with the
    /// Worker), because the lookups belong to other domain services.
    /// </summary>
    public interface IWorkflowImportTargetReader
    {
        /// <summary>Deployed functions: function id to its routes (<c>"METHOD path"</c>).</summary>
        Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> FunctionRoutesAsync(CancellationToken ct);

        /// <summary>Proxies by id.</summary>
        Task<IReadOnlySet<string>> ExistingProxiesAsync(IReadOnlyCollection<string> ids, CancellationToken ct);

        /// <summary>Proxies by slug.</summary>
        Task<IReadOnlySet<string>> ExistingProxySlugsAsync(IReadOnlyCollection<string> slugs, CancellationToken ct);

        /// <summary>Switched-on actions by name.</summary>
        Task<IReadOnlySet<string>> ExistingActionsAsync(IReadOnlyCollection<string> names, CancellationToken ct);

        /// <summary>Data Gateway entity collections by collection name.</summary>
        Task<IReadOnlySet<string>> ExistingCollectionsAsync(IReadOnlyCollection<string> names, CancellationToken ct);

        /// <summary>Data Gateway entity schemas by schema name.</summary>
        Task<IReadOnlySet<string>> ExistingSchemasAsync(IReadOnlyCollection<string> names, CancellationToken ct);

        /// <summary>Roles by slug.</summary>
        Task<IReadOnlySet<string>> ExistingRolesAsync(IReadOnlyCollection<string> slugs, CancellationToken ct);

        /// <summary>Permissions by resource key.</summary>
        Task<IReadOnlySet<string>> ExistingPermissionsAsync(IReadOnlyCollection<string> resources, CancellationToken ct);

        /// <summary>Users by id.</summary>
        Task<IReadOnlySet<string>> ExistingUsersAsync(IReadOnlyCollection<string> ids, CancellationToken ct);

        /// <summary>IAM client credentials by client id (existence only; the secret never leaves the adapter).</summary>
        Task<IReadOnlySet<string>> ExistingClientCredentialsAsync(IReadOnlyCollection<string> ids, CancellationToken ct);

        /// <summary>Mail templates by name.</summary>
        Task<IReadOnlySet<string>> ExistingMailTemplatesAsync(IReadOnlyCollection<string> names, CancellationToken ct);

        /// <summary>Notification configurations by name.</summary>
        Task<IReadOnlySet<string>> ExistingNotificationConfigsAsync(IReadOnlyCollection<string> names, CancellationToken ct);

        /// <summary>Storage files by id.</summary>
        Task<IReadOnlySet<string>> ExistingFilesAsync(IReadOnlyCollection<string> ids, CancellationToken ct);

        /// <summary>Workflows the caller may see that have an Error Trigger, by id.</summary>
        Task<IReadOnlySet<string>> ExistingAlertTargetsAsync(IReadOnlyCollection<string> ids, CancellationToken ct);

        /// <summary>Enabled organizations among the ids. <c>default</c> is never stored, so never among them.</summary>
        Task<IReadOnlySet<string>> ExistingOrganizationsAsync(IReadOnlyCollection<string> ids, CancellationToken ct);

        /// <summary>The enabled organizations to pick from (the first page), without <c>default</c>.</summary>
        Task<IReadOnlyList<PreviewOption>> EnabledOrganizationsAsync(CancellationToken ct);

        /// <summary>How many workflows the caller may see have each name (only names with at least one).</summary>
        Task<IReadOnlyDictionary<string, int>> WorkflowNamesCountAsync(IReadOnlyCollection<string> names, CancellationToken ct);
    }
}
