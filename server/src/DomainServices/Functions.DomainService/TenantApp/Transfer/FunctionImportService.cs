using System.Security.Cryptography;
using Functions.DomainService.TenantApp.Tenants;
using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.TenantApp.Transfer
{
    /// <summary>
    /// Step 1 and 2 of an import: read the source (an export zip), check it, and answer a review against the caller's draft. The review is stored for 30 minutes,
    /// tied to the caller, this project and the draft version; nothing changes in the draft here.
    /// </summary>
    public interface IFunctionImportService
    {
        Task<ImportPreview> PreviewZipAsync(string tenantId, string userId, Stream zip, long length, string? fileName, CancellationToken cancellationToken = default);

        /// <summary>The draft, incoming and base content of one file of a review (for its diff).</summary>
        Task<ImportFileContent> GetFileAsync(string tenantId, string userId, string previewId, string path, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionImportService"/>
    public sealed class FunctionImportService(
        ITransferReader reader, IProjectDirectoryRepository directory, IImportPreviewRepository previews, IFunctionAppConfigService config) : IFunctionImportService
    {
        public static readonly TimeSpan PreviewLifetime = TimeSpan.FromMinutes(30);
        public const string ZipSource = "zip";
        private const int StatusBatch = FunctionAppConfigService.MaxStatusNames;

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

        public async Task<ImportFileContent> GetFileAsync(string tenantId, string userId, string previewId, string path, CancellationToken cancellationToken = default)
        {
            var preview = await LoadPreviewAsync(previews, tenantId, userId, previewId, cancellationToken);
            WorkspacePathRules.RequireExisting(path);
            var draft = await reader.LoadDraftAsync(tenantId, userId, cancellationToken);
            var incoming = preview.Incoming.Where(f => f.Path == path).ToList();
            var incomingText = incoming.Count == 0 ? null : (await reader.ContentsAsync(tenantId, incoming, cancellationToken))[path];
            return new ImportFileContent(path, draft.Files.GetValueOrDefault(path), incomingText, draft.Base.GetValueOrDefault(path));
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
