using System.Security.Cryptography;
using Functions.DomainService.TenantApp.Tenants;
using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.TenantApp.Transfer
{
    /// <summary>
    /// Step 1 and 2 of an import: read the source (an export zip, or the live or a saved version of another project the
    /// caller can open), check it, and answer a review against the caller's draft. The review is stored for 30 minutes,
    /// tied to the caller, this project and the draft version; nothing changes in the draft here.
    /// </summary>
    public interface IFunctionImportService
    {
        Task<ImportPreview> PreviewZipAsync(string tenantId, string userId, Stream zip, long length, string? fileName, CancellationToken cancellationToken = default);
        Task<ImportPreview> PreviewProjectAsync(string tenantId, string userId, ImportFromProjectRequest request, CancellationToken cancellationToken = default);

        /// <summary>The draft, incoming and base content of one file of a review (for its diff).</summary>
        Task<ImportFileContent> GetFileAsync(string tenantId, string userId, string previewId, string path, CancellationToken cancellationToken = default);

        /// <summary>Other projects the caller can open (import sources).</summary>
        Task<IReadOnlyList<TransferProjectView>> ListProjectsAsync(string tenantId, string userId, CancellationToken cancellationToken = default);

        /// <summary>Live and the newest saved versions of a project the caller can open; 404 otherwise.</summary>
        Task<TransferVersionsView> ListVersionsAsync(string tenantId, string userId, string projectId, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionImportService"/>
    public sealed class FunctionImportService(
        ITransferReader reader, IProjectDirectoryRepository directory, IImportPreviewRepository previews, IFunctionAppConfigService config) : IFunctionImportService
    {
        public static readonly TimeSpan PreviewLifetime = TimeSpan.FromMinutes(30);
        public const string ZipSource = "zip";
        public const string ProjectSource = "project";
        private const int MaxVersions = 50;
        private const int StatusBatch = FunctionAppConfigService.MaxStatusNames;
        private const string NoSuchProject = "No such project, or you cannot open it.";

        /// <summary>A checked source: files, names from its manifest and how to show it.</summary>
        private sealed record Source(IReadOnlyDictionary<string, string> Files, IReadOnlyList<string> ConfigNames, IReadOnlyList<string> SecretNames, ImportSourceView View);

        public async Task<ImportPreview> PreviewZipAsync(string tenantId, string userId, Stream zip, long length, string? fileName, CancellationToken cancellationToken = default)
        {
            FunctionAppTenantIds.Require(tenantId);
            WorkspaceService.RequireUser(userId);
            var bundle = TransferZip.Read(zip, length);
            var manifest = bundle.Manifest;
            var version = manifest.Version is { } number ? $"v{number}" : manifest.Source;
            var label = manifest.ProjectName.Length > 0 ? manifest.ProjectName : (fileName ?? "zip");
            var view = new ImportSourceView(ZipSource, label, NullIfEmpty(manifest.ProjectName), NullIfEmpty(version), ShortName(fileName), bundle.Files.Count);
            return await PreviewAsync(tenantId, userId, new Source(bundle.Files, manifest.ConfigNames, manifest.SecretNames, view), cancellationToken);
        }

        public async Task<ImportPreview> PreviewProjectAsync(string tenantId, string userId, ImportFromProjectRequest request, CancellationToken cancellationToken = default)
        {
            FunctionAppTenantIds.Require(tenantId);
            WorkspaceService.RequireUser(userId);
            ArgumentNullException.ThrowIfNull(request);
            var project = await RequireOpenableAsync(tenantId, userId, request.ProjectId, cancellationToken);
            var app = await directory.GetFunctionAppAsync(project.ProjectId, cancellationToken);
            var isLive = string.IsNullOrEmpty(request.Version) || request.Version == TransferVersions.Live;
            var commitId = isLive ? app?.DeployedCommitId : request.Version;
            if (commitId is null) throw FunctionAppException.NotFound($"Nothing is live in {project.Name} yet. Pick a saved version.");
            var commit = await reader.GetCommitAsync(project.ProjectId, commitId, cancellationToken);
            var number = await reader.NumberOfAsync(commit, cancellationToken);
            var files = await reader.ContentsAsync(project.ProjectId, commit.Files, cancellationToken);
            var version = isLive ? $"Live v{number}" : $"v{number}";
            var view = new ImportSourceView(ProjectSource, $"{project.Name} · {version}", project.Name, version, null, files.Count);
            var configNames = (app?.Config.Keys ?? Enumerable.Empty<string>()).Order(StringComparer.Ordinal).ToList();
            var secretNames = (app?.SecretNames ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            return await PreviewAsync(tenantId, userId, new Source(files, configNames, secretNames, view), cancellationToken);
        }

        public async Task<ImportFileContent> GetFileAsync(string tenantId, string userId, string previewId, string path, CancellationToken cancellationToken = default)
        {
            var preview = await LoadPreviewAsync(previews, tenantId, userId, previewId, cancellationToken);
            WorkspacePathRules.Require(path);
            var draft = await reader.LoadDraftAsync(tenantId, userId, cancellationToken);
            var incoming = preview.Incoming.Where(f => f.Path == path).ToList();
            var incomingText = incoming.Count == 0 ? null : (await reader.ContentsAsync(tenantId, incoming, cancellationToken))[path];
            return new ImportFileContent(path, draft.Files.GetValueOrDefault(path), incomingText, draft.Base.GetValueOrDefault(path));
        }

        public async Task<IReadOnlyList<TransferProjectView>> ListProjectsAsync(string tenantId, string userId, CancellationToken cancellationToken = default)
        {
            WorkspaceService.RequireUser(userId);
            return [.. (await directory.ListOpenableAsync(userId, cancellationToken)).Where(p => p.ProjectId != tenantId)];
        }

        public async Task<TransferVersionsView> ListVersionsAsync(string tenantId, string userId, string projectId, CancellationToken cancellationToken = default)
        {
            WorkspaceService.RequireUser(userId);
            var project = await RequireOpenableAsync(tenantId, userId, projectId, cancellationToken);
            var versions = await reader.NewestAsync(project.ProjectId, MaxVersions, cancellationToken);
            var liveId = (await directory.GetFunctionAppAsync(project.ProjectId, cancellationToken))?.DeployedCommitId;
            TransferVersionView? live = null;
            if (liveId is not null)
            {
                live = versions.FirstOrDefault(v => v.CommitId == liveId);
                if (live is null)
                {
                    var commit = await reader.GetCommitAsync(project.ProjectId, liveId, cancellationToken);
                    live = new TransferVersionView(commit.Id, await reader.NumberOfAsync(commit, cancellationToken), commit.Message, commit.AuthorEmail, commit.CreatedAt);
                }
            }
            return new TransferVersionsView(live, versions);
        }

        /// <summary>The preview of the caller in this project, or 404 when it is unknown, someone else's or expired.</summary>
        internal static async Task<ImportPreviewEntity> LoadPreviewAsync(IImportPreviewRepository store, string tenantId, string userId, string previewId, CancellationToken cancellationToken)
        {
            WorkspaceService.RequireUser(userId);
            var preview = string.IsNullOrEmpty(previewId) ? null : await store.GetAsync(tenantId, previewId, cancellationToken);
            if (preview is null || preview.UserId != userId || preview.ExpiresAt <= DateTime.UtcNow)
                throw FunctionAppException.NotFound("This import review has expired or does not exist. Start the import again.");
            return preview;
        }

        /// <summary>Another project the caller created or is a confirmed member of; 400 for this project, 404 otherwise.</summary>
        private async Task<TransferProjectView> RequireOpenableAsync(string tenantId, string userId, string? projectId, CancellationToken cancellationToken)
        {
            if (!FunctionAppTenantIds.IsValid(projectId)) throw FunctionAppException.NotFound(NoSuchProject);
            if (projectId == tenantId) throw FunctionAppException.BadRequest("Pick another project. To go back to a version of this project, use History.");
            var openable = await directory.ListOpenableAsync(userId, cancellationToken);
            return openable.FirstOrDefault(p => p.ProjectId == projectId) ?? throw FunctionAppException.NotFound(NoSuchProject);
        }

        private async Task<ImportPreview> PreviewAsync(string tenantId, string userId, Source source, CancellationToken cancellationToken)
        {
            ImportRules.RequireIncoming(source.Files);
            var draft = await reader.LoadDraftAsync(tenantId, userId, cancellationToken);
            await reader.RequireResolvedAsync(tenantId, draft.Copy, cancellationToken);
            ImportRules.RequireNoCaseClash(source.Files.Keys, draft.Files.Keys);

            var now = DateTime.UtcNow;
            var entity = new ImportPreviewEntity
            {
                Id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),
                TenantId = tenantId,
                UserId = userId,
                DraftVersion = draft.Copy.Version,
                SourceKind = source.View.Kind,
                SourceLabel = source.View.Label,
                Incoming = await reader.StoreAsync(tenantId, source.Files, cancellationToken),
                CreatedAt = now,
                ExpiresAt = now + PreviewLifetime,
            };
            await previews.InsertAsync(entity, cancellationToken);

            var plan = ImportPlanner.Plan(new ImportSides(draft.Files, draft.Base, source.Files));
            var names = await NamesAsync(tenantId, source, cancellationToken);
            var projectName = await directory.GetNameAsync(tenantId, cancellationToken) ?? string.Empty;
            return new ImportPreview(entity.Id, entity.ExpiresAt, source.View, projectName, draft.Copy.BaseCommitId, draft.Copy.Version,
                [.. plan.Files.Select(f => new ImportFileEntry(f.Path, f.Status, f.Conflict, f.Additions, f.Deletions))],
                plan.Packages, plan.Settings, names);
        }

        /// <summary>The source's config and secret names, each marked missing when this project cannot give it a value yet.</summary>
        private async Task<IReadOnlyList<ImportNameEntry>> NamesAsync(string tenantId, Source source, CancellationToken cancellationToken)
        {
            var result = new List<ImportNameEntry>();
            for (var start = 0; start < Math.Max(source.ConfigNames.Count, source.SecretNames.Count); start += StatusBatch)
            {
                var keys = source.ConfigNames.Skip(start).Take(StatusBatch).ToList();
                var secrets = source.SecretNames.Skip(start).Take(StatusBatch).ToList();
                var status = await config.GetStatusAsync(tenantId, string.Join(',', keys), string.Join(',', secrets), cancellationToken);
                result.AddRange(keys.Select(k => new ImportNameEntry(k, "config", !(status.Config.GetValueOrDefault(k)?.Set ?? false))));
                result.AddRange(secrets.Select(s => new ImportNameEntry(s, "secret", !(status.Secrets.GetValueOrDefault(s)?.Set ?? false))));
            }
            return result;
        }

        private static string? NullIfEmpty(string? text) => string.IsNullOrEmpty(text) ? null : text;

        private static string? ShortName(string? fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return null;
            var name = new string([.. Path.GetFileName(fileName.Replace('\\', '/')).Where(c => !char.IsControl(c))]);
            return name.Length <= 120 ? name : name[..120];
        }
    }
}
