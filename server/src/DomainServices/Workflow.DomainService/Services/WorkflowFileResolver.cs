using Blocks.Genesis;
using DomainService.Storage;
using Microsoft.Extensions.Options;
using MimeKit;
using StorageDriver;

namespace Workflow.DomainService.Services
{
    /// <summary>Limits and identity for reading Storage files in a workflow step, bound from <c>WorkflowFiles</c>.</summary>
    public sealed class WorkflowFileOptions
    {
        public const string SectionName = "WorkflowFiles";

        /// <summary>
        /// Principal files are read as when the run has no caller (scheduled and other worker runs). Storage
        /// allows it the workflow organization's Organization-access files without any grant.
        /// </summary>
        public string SystemUserId { get; set; } = "blocks-workflow-service";

        /// <summary>Time allowed to download one file, the same as a webhook upload.</summary>
        public int DownloadTimeoutSeconds { get; set; } = 120;

        /// <summary>Files per request, the same as a webhook.</summary>
        public int MaxFileCount { get; set; } = 10;

        /// <summary>Bytes per request, files and decoded base64 together (50 MiB, the same as a webhook).</summary>
        public long MaxTotalBytes { get; set; } = 50L * 1024 * 1024;
    }

    /// <summary>One file a step asks for, and the body field (form or part name) that asked for it.</summary>
    public sealed record WorkflowFileRequest(string FileId, string Key);

    /// <summary>
    /// Where a step reads files: the run's tenant, the workflow definition's organization (used when the run
    /// has no caller and its own context carries no organization), and the bytes the request already holds
    /// (decoded base64), which count toward <see cref="WorkflowFileOptions.MaxTotalBytes"/>.
    /// </summary>
    public sealed record WorkflowFileScope(string TenantId, string WorkflowOrganizationId, long BytesAlreadyUsed = 0);

    /// <summary>A file copied to a temp file. The temp file belongs to the <see cref="WorkflowTempFiles"/> that created it.</summary>
    public sealed record WorkflowResolvedFile(string FileId, string Key, string TempPath, string Name, string ContentType, long Length);

    /// <summary>
    /// A step's failure to read a file, before anything is sent. <see cref="Code"/> is the stable error code
    /// for the request log; the message names the file id and the field, never a URL or file content.
    /// </summary>
    public sealed class WorkflowFileException : Exception
    {
        public WorkflowFileException() : this(string.Empty, string.Empty) { }

        public WorkflowFileException(string message) : this(string.Empty, message) { }

        public WorkflowFileException(string message, Exception innerException) : this(string.Empty, message, innerException) { }

        public WorkflowFileException(string code, string message, Exception? inner = null) : base(message, inner)
        {
            Code = code;
        }

        public string Code { get; }

        public static WorkflowFileException NotReadable(string fileId, string key) => new("FileNotReadable",
            $"File '{fileId}' in '{key}' could not be read. It is missing, or this workflow run has no access to it.");

        public static WorkflowFileException TooMany(int count, int max) => new("TooManyFiles",
            $"The request has {count} files; at most {max} are allowed.");

        public static WorkflowFileException TooLarge(long maxBytes) => new("BodyTooLarge",
            $"Files and binary data total more than {FormatMebibytes(maxBytes)}.");

        public static WorkflowFileException DownloadFailed(string fileId, string reason, Exception? inner = null) => new("FileDownloadFailed",
            $"File '{fileId}' could not be downloaded ({reason}).", inner);

        private static string FormatMebibytes(long bytes) => bytes % (1024 * 1024) == 0
            ? $"{bytes / (1024 * 1024)} MiB"
            : $"{bytes} bytes";
    }

    /// <summary>
    /// Temp files created for one request. Disposing deletes every one of them, so a step disposes this when
    /// the item's request finishes, whether it succeeded, failed or was cancelled.
    /// </summary>
    public sealed class WorkflowTempFiles : IDisposable
    {
        private readonly List<string> _paths = new();

        public IReadOnlyList<string> Paths => _paths;

        /// <summary>Creates an empty temp file, registers it for deletion and opens it for writing.</summary>
        public FileStream CreateForWrite(out string path)
        {
            path = Path.Combine(Path.GetTempPath(), $"blocks-wf-{Guid.NewGuid():N}.tmp");
            _paths.Add(path);
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                BufferSize = 81920,
                Options = FileOptions.Asynchronous,
            };
            // Request files can be private: readable by this process's user only.
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            return new FileStream(path, options);
        }

        public void Dispose()
        {
            foreach (var path in _paths)
            {
                try
                {
                    File.Delete(path);
                }
                catch (IOException)
                {
                    // Best effort: the OS temp folder is cleaned anyway, and a failure here must not hide the step's result.
                }
                catch (UnauthorizedAccessException)
                {
                    // Same as above.
                }
            }
            _paths.Clear();
        }
    }

    public interface IWorkflowFileResolver
    {
        WorkflowFileOptions Options { get; }

        /// <summary>
        /// Copies each file to a temp file registered in <paramref name="tempFiles"/>, in order. Throws
        /// <see cref="WorkflowFileException"/> for a missing or unreadable file, too many files, too many bytes
        /// or a failed download; files already copied stay registered, so disposing the set removes them.
        /// </summary>
        Task<IReadOnlyList<WorkflowResolvedFile>> ResolveAsync(
            IReadOnlyList<WorkflowFileRequest> files, WorkflowFileScope scope, WorkflowTempFiles tempFiles, CancellationToken ct = default);
    }

    /// <summary>
    /// Reads Storage files for a workflow step through the in-process storage driver: a pre-signed URL, then a
    /// streamed download to a temp file, so no file is held in memory. Files are read as the run's caller when
    /// it has one, otherwise as <see cref="WorkflowFileOptions.SystemUserId"/> in the run's tenant, carrying
    /// the run's organization (or the workflow's when the run has none). Storage decides access; a missing
    /// file and a refused one look the same and are both reported as not readable.
    /// </summary>
    public sealed class WorkflowFileResolver : IWorkflowFileResolver
    {
        public const string HttpClientName = "WorkflowFiles";
        private const int _copyBufferBytes = 81920;

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IStorageDriverService? _storage;

        public WorkflowFileResolver(
            IHttpClientFactory httpClientFactory,
            IOptions<WorkflowFileOptions> options,
            IStorageDriverService? storage = null)
        {
            ArgumentNullException.ThrowIfNull(options);
            _httpClientFactory = httpClientFactory;
            _storage = storage;
            Options = options.Value;
        }

        public WorkflowFileOptions Options { get; }

        public async Task<IReadOnlyList<WorkflowResolvedFile>> ResolveAsync(
            IReadOnlyList<WorkflowFileRequest> files, WorkflowFileScope scope, WorkflowTempFiles tempFiles, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(files);
            ArgumentNullException.ThrowIfNull(scope);
            ArgumentNullException.ThrowIfNull(tempFiles);
            if (files.Count == 0) return [];
            if (files.Count > Options.MaxFileCount)
                throw WorkflowFileException.TooMany(files.Count, Options.MaxFileCount);

            var ambient = BlocksContext.GetContext();
            var useCaller = !string.IsNullOrWhiteSpace(ambient?.UserId);
            var organizationId = useCaller ? string.Empty : ServiceOrganization(ambient, scope);

            // No storage in this host, or no organization to read as: Storage would refuse every file, so
            // nothing is asked of it.
            if (_storage is null || (!useCaller && organizationId.Length == 0))
                throw WorkflowFileException.NotReadable(files[0].FileId, files[0].Key);

            var resolved = new List<WorkflowResolvedFile>(files.Count);
            var total = scope.BytesAlreadyUsed;
            try
            {
                if (!useCaller)
                    BlocksContext.SetContext(ServiceContext(ambient, scope.TenantId, organizationId), false);

                foreach (var file in files)
                {
                    var one = await ResolveOneAsync(file, total, tempFiles, ct).ConfigureAwait(false);
                    total += one.Length;
                    resolved.Add(one);
                }
            }
            finally
            {
                if (!useCaller)
                    BlocksContext.SetContext(ambient, false);
            }
            return resolved;
        }

        /// <summary>The run's organization when it has one, else the workflow definition's; empty only when both are.</summary>
        internal static string ServiceOrganization(BlocksContext? ambient, WorkflowFileScope scope)
        {
            if (!string.IsNullOrWhiteSpace(ambient?.OrganizationId)) return ambient.OrganizationId;
            return scope.WorkflowOrganizationId?.Trim() ?? string.Empty;
        }

        private BlocksContext ServiceContext(BlocksContext? ambient, string tenantId, string organizationId) =>
            BlocksContext.Create(
                tenantId: tenantId,
                roles: [],
                userId: Options.SystemUserId,
                isAuthenticated: false,
                requestUri: string.Empty,
                organizationId: organizationId,
                expireOn: DateTime.MinValue,
                email: string.Empty,
                permissions: [],
                userName: Options.SystemUserId,
                phoneNumber: string.Empty,
                displayName: Options.SystemUserId,
                oauthToken: string.Empty,
                originalTenantId: string.IsNullOrWhiteSpace(ambient?.OriginalTenantId) ? tenantId : ambient.OriginalTenantId,
                applicationDomain: string.Empty);

        private async Task<WorkflowResolvedFile> ResolveOneAsync(
            WorkflowFileRequest file, long totalSoFar, WorkflowTempFiles tempFiles, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            FileResponse? info;
            try
            {
                // The lookup gets the same time limit as a download, so a hung Storage call cannot hold the step.
                info = await _storage!.GetUrlForDownloadFileAsync(new GetFileRequest { FileId = file.FileId })
                    .WaitAsync(TimeSpan.FromSeconds(Options.DownloadTimeoutSeconds), ct).ConfigureAwait(false);
            }
            catch (TimeoutException ex)
            {
                throw WorkflowFileException.DownloadFailed(file.FileId, "timeout", ex);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw WorkflowFileException.DownloadFailed(file.FileId, "storage error", ex);
            }

            // Missing, refused, quarantined and rejected files all come back without a URL.
            if (info is null || string.IsNullOrWhiteSpace(info.Url))
                throw WorkflowFileException.NotReadable(file.FileId, file.Key);

            // Stop before downloading when Storage already says the file does not fit.
            if (info.SizeInBytes > 0 && totalSoFar + info.SizeInBytes > Options.MaxTotalBytes)
                throw WorkflowFileException.TooLarge(Options.MaxTotalBytes);

            var name = FileName(info.Name, file.FileId);
            var (path, length) = await DownloadAsync(file.FileId, new Uri(info.Url), totalSoFar, tempFiles, ct).ConfigureAwait(false);
            return new WorkflowResolvedFile(file.FileId, file.Key, path, name, MimeTypes.GetMimeType(name), length);
        }

        private async Task<(string Path, long Length)> DownloadAsync(
            string fileId, Uri url, long totalSoFar, WorkflowTempFiles tempFiles, CancellationToken ct)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(Options.DownloadTimeoutSeconds));
            var client = _httpClientFactory.CreateClient(HttpClientName);
            // The timeout is per file and set above; the client's own must not cut a slow large file short.
            client.Timeout = Timeout.InfiniteTimeSpan;
            try
            {
                using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    throw WorkflowFileException.DownloadFailed(fileId, $"status {(int)response.StatusCode}");

                var declared = response.Content.Headers.ContentLength;
                if (declared is > 0 && totalSoFar + declared.Value > Options.MaxTotalBytes)
                    throw WorkflowFileException.TooLarge(Options.MaxTotalBytes);

                var source = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                await using var sourceScope = source.ConfigureAwait(false);
                var target = tempFiles.CreateForWrite(out var path);
                await using var targetScope = target.ConfigureAwait(false);
                var buffer = new byte[_copyBufferBytes];
                long length = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
                {
                    length += read;
                    // Stop as soon as the running total passes the limit, whatever the file claimed.
                    if (totalSoFar + length > Options.MaxTotalBytes)
                        throw WorkflowFileException.TooLarge(Options.MaxTotalBytes);
                    await target.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
                }
                return (path, length);
            }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
            {
                throw WorkflowFileException.DownloadFailed(fileId, "timeout", ex);
            }
            catch (HttpRequestException ex)
            {
                throw WorkflowFileException.DownloadFailed(fileId, "connection failed", ex);
            }
            catch (IOException ex)
            {
                // A connection reset while reading the body, or a temp file that cannot be written.
                throw WorkflowFileException.DownloadFailed(fileId, "connection failed", ex);
            }
        }

        /// <summary>The Storage name without directory parts or line breaks, else the file id.</summary>
        internal static string FileName(string? name, string fileId)
        {
            var candidate = (name ?? string.Empty)
                .Replace('\r', ' ')
                .Replace('\n', ' ')
                .Replace('\\', '_')
                .Replace('/', '_')
                .Trim();
            return candidate.Length == 0 ? fileId : candidate;
        }
    }
}
