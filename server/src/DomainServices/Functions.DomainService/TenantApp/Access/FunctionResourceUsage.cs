using Functions.DomainService.TenantApp.Tenants;
using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.TenantApp.Access
{
    /// <summary>Which <c>access.resource</c> the function settings name: in the live commit, the head and the working copies.</summary>
    public interface IFunctionResourceUsage
    {
        /// <summary>Function id to resource, for the private functions of the commit live in the pods (empty when none is live).</summary>
        Task<IReadOnlyDictionary<string, string>> LiveAsync(string tenantId, CancellationToken cancellationToken = default);

        /// <summary>Resources the live commit, the head commit or any user's working copy (saved draft) names.</summary>
        Task<IReadOnlySet<string>> InUseAsync(string tenantId, CancellationToken cancellationToken = default);

        /// <summary>The resource of one function in the user's working copy (the head when the user has none), or null.</summary>
        Task<string?> DraftResourceAsync(string tenantId, string userId, string functionId, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionResourceUsage"/>
    public sealed class FunctionResourceUsage(
        IFunctionAppTenantRepository tenants, IWorkspaceCommitRepository commits, IWorkingCopyRepository copies, IWorkspaceBlobRepository blobs) : IFunctionResourceUsage
    {
        public async Task<IReadOnlyDictionary<string, string>> LiveAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            var tenant = await tenants.GetAsync(tenantId, cancellationToken);
            return await ResourcesOfCommitAsync(tenantId, tenant?.DeployedCommitId, cancellationToken);
        }

        public async Task<IReadOnlySet<string>> InUseAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            used.UnionWith((await LiveAsync(tenantId, cancellationToken)).Values);
            var head = await commits.GetHeadAsync(tenantId, cancellationToken);
            used.UnionWith((await ResourcesOfCommitAsync(tenantId, head?.CommitId, cancellationToken)).Values);
            foreach (var files in await copies.GetAllFilesAsync(tenantId, cancellationToken))
                used.UnionWith((await ResourcesOfAsync(tenantId, files, cancellationToken)).Values);
            return used;
        }

        public async Task<string?> DraftResourceAsync(string tenantId, string userId, string functionId, CancellationToken cancellationToken = default)
        {
            var copy = await copies.GetAsync(tenantId, userId, cancellationToken);
            IReadOnlyList<WorkspaceFileRef> files;
            if (copy is not null)
            {
                files = copy.Files;
            }
            else
            {
                var head = await commits.GetHeadAsync(tenantId, cancellationToken);
                files = head?.CommitId is null ? [] : (await commits.GetAsync(tenantId, head.CommitId, cancellationToken))?.Files ?? [];
            }
            var path = WorkspacePathRules.FunctionSettingsPath(functionId);
            return (await ResourcesOfAsync(tenantId, [.. files.Where(f => f.Path == path)], cancellationToken)).GetValueOrDefault(functionId);
        }

        private async Task<IReadOnlyDictionary<string, string>> ResourcesOfCommitAsync(string tenantId, string? commitId, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(commitId)) return new Dictionary<string, string>();
            var commit = await commits.GetAsync(tenantId, commitId, cancellationToken);
            return commit is null ? new Dictionary<string, string>() : await ResourcesOfAsync(tenantId, commit.Files, cancellationToken);
        }

        private async Task<IReadOnlyDictionary<string, string>> ResourcesOfAsync(string tenantId, IReadOnlyList<WorkspaceFileRef> files, CancellationToken cancellationToken)
        {
            var settings = files
                .Select(f => (File: f, FunctionId: FunctionIdOfSettings(f.Path)))
                .Where(s => s.FunctionId is not null)
                .ToList();
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (settings.Count == 0) return result;
            var contents = await blobs.GetManyAsync(tenantId, settings.Select(s => s.File.Hash).Distinct(), cancellationToken);
            foreach (var (file, functionId) in settings)
            {
                var resource = WorkspaceAccessRules.ResourceOf(contents.GetValueOrDefault(file.Hash));
                if (resource is not null) result[functionId!] = resource;
            }
            return result;
        }

        /// <summary>The function id of <c>.blocks/functions/&lt;id&gt;.json</c>, or null for any other path.</summary>
        internal static string? FunctionIdOfSettings(string path)
        {
            const string Extension = ".json";
            if (!path.StartsWith(WorkspacePathRules.FunctionSettingsFolder, StringComparison.Ordinal) || !path.EndsWith(Extension, StringComparison.Ordinal)) return null;
            var id = path[WorkspacePathRules.FunctionSettingsFolder.Length..^Extension.Length];
            return WorkspacePathRules.IsFunctionId(id) ? id : null;
        }
    }
}
