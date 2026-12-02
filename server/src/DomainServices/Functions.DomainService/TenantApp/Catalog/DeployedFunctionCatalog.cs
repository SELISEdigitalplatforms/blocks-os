using System.Collections.Concurrent;
using Functions.DomainService.TenantApp.Tenants;
using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.TenantApp.Catalog
{
    /// <summary>The functions of the live (deployed) commit with their visibility, access rules and routes.</summary>
    public interface IDeployedFunctionCatalog
    {
        Task<DeployedFunctionsView> ListAsync(string tenantId, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IDeployedFunctionCatalog"/>
    public sealed class DeployedFunctionCatalog : IDeployedFunctionCatalog
    {
        private const int MaxCachedCommits = 500;
        private readonly IFunctionAppTenantRepository _tenants;
        private readonly IWorkspaceCommitRepository _commits;
        private readonly IWorkspaceBlobRepository _blobs;
        // A commit never changes, so its function list is cached by tenant and commit id.
        private readonly ConcurrentDictionary<string, IReadOnlyList<DeployedFunctionView>> _cache = new(StringComparer.Ordinal);

        public DeployedFunctionCatalog(IFunctionAppTenantRepository tenants, IWorkspaceCommitRepository commits, IWorkspaceBlobRepository blobs)
        {
            _tenants = tenants;
            _commits = commits;
            _blobs = blobs;
        }

        public async Task<DeployedFunctionsView> ListAsync(string tenantId, CancellationToken cancellationToken = default)
        {
            var tenant = await _tenants.GetAsync(tenantId, cancellationToken);
            var commitId = tenant?.DeployedCommitId;
            if (string.IsNullOrEmpty(commitId)) return new DeployedFunctionsView(null, []);

            var key = tenantId + ":" + commitId;
            if (!_cache.TryGetValue(key, out var functions))
            {
                functions = await ReadAsync(tenantId, commitId, cancellationToken);
                if (_cache.Count >= MaxCachedCommits) _cache.Clear();
                _cache[key] = functions;
            }
            return new DeployedFunctionsView(commitId, functions);
        }

        private async Task<IReadOnlyList<DeployedFunctionView>> ReadAsync(string tenantId, string commitId, CancellationToken cancellationToken)
        {
            var commit = await _commits.GetAsync(tenantId, commitId, cancellationToken)
                ?? throw FunctionAppException.NotFound("The deployed version is missing.");
            var files = commit.Files.Select(f => (File: f.Path, Id: WorkspacePathRules.FunctionIdOf(f.Path))).Where(f => f.Id is not null).ToList();
            var settingsHashes = WorkspaceSnapshots.ByPath(commit.Files);
            var hashes = files
                .Select(f => settingsHashes.GetValueOrDefault(WorkspacePathRules.FunctionSettingsPath(f.Id!))?.Hash)
                .OfType<string>()
                .ToList();
            var contents = await _blobs.GetManyAsync(tenantId, hashes, cancellationToken);

            return [.. files
                .Select(f =>
                {
                    var hash = settingsHashes.GetValueOrDefault(WorkspacePathRules.FunctionSettingsPath(f.Id!))?.Hash;
                    return DeployedFunctionReader.Of(f.Id!, f.File, hash is null ? null : contents.GetValueOrDefault(hash));
                })
                .OrderBy(f => f.Id, StringComparer.Ordinal)];
        }
    }
}
