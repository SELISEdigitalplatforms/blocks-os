using Functions.DomainService.Repositories;
using Functions.DomainService.TenantApp.Logins;
using Functions.DomainService.TenantApp.Tenants;
using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.TenantApp.Migration
{
    /// <summary>
    /// Moves a project's old functions into the Function App workspace. Dry run returns the report only; a real run
    /// creates the first commit (refused when the workspace already has one) and switches the runtime to pods only
    /// when asked. The old functions are not changed, so rollback = runtime back to old.
    /// </summary>
    public interface IFunctionAppMigrationService
    {
        Task<MigrationReport> MigrateAsync(string tenantId, string? userId, string? email, bool dryRun, bool switchRuntime, CancellationToken cancellationToken = default);
    }

    /// <summary>The old function stores the migration reads (one parameter instead of two).</summary>
    public sealed record OldFunctionStores(IFunctionRepository Functions, IFunctionEventSettingsRepository Events);

    /// <inheritdoc cref="IFunctionAppMigrationService"/>
    public sealed class FunctionAppMigrationService : IFunctionAppMigrationService
    {
        private const int PageSize = 100;
        private const int MaxFunctions = 500;

        private readonly OldFunctionStores _old;
        private readonly IWorkspaceBlobRepository _blobs;
        private readonly IWorkspaceCommitRepository _commits;
        private readonly IFunctionAppSettingsService _settings;

        public FunctionAppMigrationService(OldFunctionStores old, IWorkspaceBlobRepository blobs, IWorkspaceCommitRepository commits, IFunctionAppSettingsService settings)
        {
            _old = old;
            _blobs = blobs;
            _commits = commits;
            _settings = settings;
        }

        public async Task<MigrationReport> MigrateAsync(string tenantId, string? userId, string? email, bool dryRun, bool switchRuntime, CancellationToken cancellationToken = default)
        {
            FunctionAppTenantIds.Require(tenantId);
            var plan = MigrationPlanner.Plan(await ReadOldAsync(tenantId, cancellationToken));
            if (plan.Report.Functions.Count == 0) throw FunctionAppException.BadRequest("The project has no functions to migrate.");
            if (dryRun) return plan.Report;

            WorkspaceService.RequireUser(userId);
            var head = await _commits.GetHeadAsync(tenantId, cancellationToken);
            if (!string.IsNullOrEmpty(head?.CommitId)) throw FunctionAppException.Conflict("The function app workspace already has commits; the migration runs only once.");

            var files = new List<WorkspaceFileRef>();
            // The first commit also holds the default files the migration did not write (a migrated init.ts wins).
            var all = WorkspaceDefaults.Files.Where(d => !plan.Files.ContainsKey(d.Key)).Concat(plan.Files);
            foreach (var (path, content) in all.OrderBy(f => f.Key, StringComparer.Ordinal))
            {
                WorkspacePathRules.Require(path);
                files.Add(new WorkspaceFileRef { Path = path, Hash = await _blobs.PutAsync(tenantId, content, cancellationToken), Size = WorkspacePathRules.SizeOf(content) });
            }
            WorkspacePathRules.RequireSnapshot(files);

            var commit = new WorkspaceCommitEntity
            {
                Id = Guid.NewGuid().ToString("N"), TenantId = tenantId, AuthorId = userId!, AuthorEmail = email,
                Message = $"Migrated {plan.Report.Functions.Count} functions from the old runner", CreatedAt = DateTime.UtcNow, Files = files,
            };
            await _commits.InsertAsync(commit, cancellationToken);
            if (!await _commits.MoveHeadAsync(tenantId, commit.Id, head?.Version ?? 0, cancellationToken))
            {
                await _commits.DeleteAsync(tenantId, commit.Id, CancellationToken.None);
                throw FunctionAppException.Conflict("Someone committed to the workspace meanwhile; the migration runs only on an empty workspace.");
            }

            if (switchRuntime) await _settings.SetRuntimeAsync(tenantId, FunctionAppConstants.RuntimePods, userId, cancellationToken);
            return plan.Report with { DryRun = false, CommitId = commit.Id, RuntimeSwitched = switchRuntime };
        }

        private async Task<List<OldFunction>> ReadOldAsync(string tenantId, CancellationToken cancellationToken)
        {
            var result = new List<OldFunction>();
            var page = 0;
            while (result.Count < MaxFunctions)
            {
                var (items, total) = await _old.Functions.GetAllAsync(tenantId, null, null, null, page, PageSize, cancellationToken);
                foreach (var summary in items)
                {
                    // The list may leave the source out; read each function in full.
                    var function = await _old.Functions.GetByIdAsync(tenantId, summary.ItemId, cancellationToken);
                    if (function is null || function.Deletion is not null) continue;
                    var events = await _old.Events.GetAsync(tenantId, function.ItemId, null, cancellationToken);
                    result.Add(MigrationPlanner.From(function, [.. events?.TriggerEvents ?? []]));
                }
                if (items.Count < PageSize || (long)(page + 1) * PageSize >= total) break;
                page++;
            }
            return result;
        }
    }
}
