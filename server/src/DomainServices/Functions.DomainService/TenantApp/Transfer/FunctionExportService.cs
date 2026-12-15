using System.Globalization;
using System.Text;
using Functions.DomainService.TenantApp.Audit;
using Functions.DomainService.TenantApp.Service;
using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.TenantApp.Transfer
{
    /// <summary>
    /// Export of a project's functions as one zip: the draft, the live version or a saved version. The zip holds the code,
    /// the function settings (<c>.blocks/</c>), package.json, the stored lockfile and <c>blocks-export.json</c> with the
    /// names of config values and secrets. Values never leave the project.
    /// </summary>
    public interface IFunctionExportService
    {
        /// <summary><paramref name="version"/>: <c>draft</c>, <c>live</c> or a commit id. 404 for nothing live or an unknown version.</summary>
        Task<ExportSummary> SummaryAsync(string tenantId, string userId, string? version, CancellationToken cancellationToken = default);

        /// <summary>The zip; writes an audit entry.</summary>
        Task<ExportFile> ExportAsync(string tenantId, string userId, string? version, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IFunctionExportService"/>
    public sealed class FunctionExportService(
        ITransferReader reader, IFunctionAppLockfileRepository lockfiles, IProjectDirectoryRepository directory, IFunctionAppAuditWriter audit) : IFunctionExportService
    {
        private const int MaxSlugChars = 40;

        /// <summary>The files of the chosen version and how it is named in the file and the manifest.</summary>
        private sealed record Chosen(string Source, string? CommitId, int? Number, IReadOnlyList<WorkspaceFileRef> Files);

        public async Task<ExportSummary> SummaryAsync(string tenantId, string userId, string? version, CancellationToken cancellationToken = default)
        {
            var chosen = await ChooseAsync(tenantId, userId, version, cancellationToken);
            var lockfile = await lockfiles.GetAsync(tenantId, cancellationToken);
            var name = await directory.GetNameAsync(tenantId, cancellationToken);
            var bytes = chosen.Files.Sum(f => (long)f.Size) + (lockfile is null ? 0 : Encoding.UTF8.GetByteCount(lockfile));
            var count = chosen.Files.Count + (lockfile is null ? 0 : 1);
            return new ExportSummary(FileName(name, chosen, DateTime.UtcNow), chosen.Source, chosen.CommitId, chosen.Number, count, bytes);
        }

        public async Task<ExportFile> ExportAsync(string tenantId, string userId, string? version, CancellationToken cancellationToken = default)
        {
            var chosen = await ChooseAsync(tenantId, userId, version, cancellationToken);
            var files = await reader.ContentsAsync(tenantId, chosen.Files, cancellationToken);
            var lockfile = await lockfiles.GetAsync(tenantId, cancellationToken);
            var name = await directory.GetNameAsync(tenantId, cancellationToken);
            var app = await directory.GetFunctionAppAsync(tenantId, cancellationToken);
            var now = DateTime.UtcNow;
            var manifest = new TransferManifest(TransferZip.Format, name ?? string.Empty, chosen.Source, chosen.Number, chosen.CommitId, now,
                [.. (app?.Config.Keys ?? Enumerable.Empty<string>()).Order(StringComparer.Ordinal)],
                [.. (app?.SecretNames ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]);
            var zip = TransferZip.Write(files, lockfile, manifest);
            await audit.WriteAsync(tenantId, "project.export", userId, new Dictionary<string, string>
            {
                ["source"] = chosen.Source,
                ["commitId"] = chosen.CommitId ?? string.Empty,
                ["files"] = files.Count.ToString(CultureInfo.InvariantCulture),
            }, cancellationToken);
            return new ExportFile(FileName(name, chosen, now), zip);
        }

        private async Task<Chosen> ChooseAsync(string tenantId, string userId, string? version, CancellationToken cancellationToken)
        {
            FunctionAppTenantIds.Require(tenantId);
            WorkspaceService.RequireUser(userId);
            if (string.IsNullOrEmpty(version) || version == TransferVersions.Draft)
            {
                var draft = await reader.LoadDraftAsync(tenantId, userId, cancellationToken);
                return new Chosen(TransferVersions.Draft, null, null, draft.Copy.Files);
            }
            var isLive = version == TransferVersions.Live;
            var commitId = isLive ? (await directory.GetFunctionAppAsync(tenantId, cancellationToken))?.DeployedCommitId : version;
            if (commitId is null) throw FunctionAppException.NotFound("Nothing is live yet. Export the draft or a saved version.");
            var commit = await reader.GetCommitAsync(tenantId, commitId, cancellationToken);
            return new Chosen(isLive ? TransferVersions.Live : "version", commit.Id, await reader.NumberOfAsync(commit, cancellationToken), commit.Files);
        }

        /// <summary><c>&lt;project&gt;-&lt;draft|live-vN|vN&gt;-&lt;yyyy-mm-dd&gt;.zip</c>; the project part is letters, digits and dashes.</summary>
        internal static string FileName(string? projectName, string source, int? number, DateTime at)
        {
            var label = source switch
            {
                TransferVersions.Draft => TransferVersions.Draft,
                TransferVersions.Live => $"live-v{number}",
                _ => $"v{number}",
            };
            return $"{Slug(projectName)}-{label}-{at.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.zip";
        }

        private static string FileName(string? projectName, Chosen chosen, DateTime at) => FileName(projectName, chosen.Source, chosen.Number, at);

        private static string Slug(string? name)
        {
            var builder = new StringBuilder();
            foreach (var c in (name ?? string.Empty).ToLowerInvariant())
            {
                if (char.IsAsciiLetterOrDigit(c)) builder.Append(c);
                else if (builder.Length > 0 && builder[^1] != '-') builder.Append('-');
            }
            var slug = builder.ToString().Trim('-');
            if (slug.Length > MaxSlugChars) slug = slug[..MaxSlugChars].Trim('-');
            return slug.Length == 0 ? "functions" : slug;
        }
    }
}
