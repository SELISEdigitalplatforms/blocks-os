using System.Security.Cryptography;
using Blocks.Genesis;
using DomainService.Storage;
using Microsoft.Extensions.Logging;
using StorageDriver;

namespace Localization.DomainService.Services.Import
{
    /// <summary>
    /// An import file read from Storage: its metadata, the parsed rows and the sha256 of its bytes, or the error code
    /// (with its HTTP status and problems) of why it could not be read or was refused.
    /// </summary>
    internal sealed class UilmImportFile
    {
        public FileResponse? File { get; init; }
        public ParsedImportFile? Parsed { get; init; }
        public string? Hash { get; init; }
        public string? ErrorCode { get; init; }
        public int StatusCode { get; init; } = 200;
        public IReadOnlyList<UilmImportProblem>? Problems { get; init; }

        /// <summary>Why the file was refused (it names the problems, never a value); null when it was not refused.</summary>
        public UilmImportException? Refusal { get; init; }

        public static UilmImportFile Failed(string code, int statusCode, FileResponse? file = null, IReadOnlyList<UilmImportProblem>? problems = null) =>
            new() { ErrorCode = code, StatusCode = statusCode, File = file, Problems = problems };
    }

    /// <summary>
    /// A read-only stream over a download that hashes (sha256) what it reads and refuses to read past a size:
    /// <c>FILE_TOO_LARGE</c> (413) as soon as more than the limit has arrived.
    /// </summary>
    internal sealed class UilmImportHashingStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _maxBytes;
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly CancellationToken _readToken;
        private long _read;

        /// <param name="inner">The body.</param>
        /// <param name="maxBytes">The size limit.</param>
        /// <param name="readToken">
        /// Applies to every read, whatever token the reader passes: a reader above may not pass one (Newtonsoft's async
        /// JSON reader reads through <see cref="TextReader"/> without a token), and a stalled body must still end at the deadline.
        /// </param>
        public UilmImportHashingStream(Stream inner, long maxBytes, CancellationToken readToken = default)
        {
            _inner = inner;
            _maxBytes = maxBytes;
            _readToken = readToken;
        }

        /// <summary>How many bytes were read so far.</summary>
        public long BytesRead => _read;

        /// <summary>Reads the rest of the stream (a parser may stop before trailing whitespace), then returns the lower-case hex sha256.</summary>
        public async Task<string> FinishAsync(CancellationToken cancellationToken)
        {
            var buffer = new byte[81920];
            while (await ReadAsync(buffer, cancellationToken).ConfigureAwait(false) > 0)
            {
                // Only hashed and counted.
            }
            return Convert.ToHexStringLower(_hash.GetHashAndReset());
        }

        private int Counted(ReadOnlySpan<byte> data)
        {
            _read += data.Length;
            if (_read > _maxBytes)
            {
                throw new UilmImportException(UilmImportErrorCodes.FileTooLarge, 413);
            }
            _hash.AppendData(data);
            return data.Length;
        }

        // A synchronous read also ends at the deadline: it waits on the asynchronous one (no synchronization context in a worker).
        public override int Read(byte[] buffer, int offset, int count) =>
            _readToken.CanBeCanceled
                ? ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult()
                : Counted(buffer.AsSpan(offset, _inner.Read(buffer, offset, count)));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read;
            if (!_readToken.CanBeCanceled || _readToken == cancellationToken)
            {
                read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            }
            else if (!cancellationToken.CanBeCanceled)
            {
                read = await _inner.ReadAsync(buffer, _readToken).ConfigureAwait(false);
            }
            else
            {
                using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _readToken);
                read = await _inner.ReadAsync(buffer, both.Token).ConfigureAwait(false);
            }
            return Counted(buffer.Span[..read]);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _hash.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Reads an import file from the caller's tenant Storage as a stream, never more than the size limit.</summary>
    internal static partial class UilmImportFileReader
    {
        /// <summary>The named client the download uses; registered with <see cref="UilmImportLimits.DownloadTimeout"/>.</summary>
        public const string HttpClientName = "UilmImportDownload";

        [LoggerMessage(Level = LogLevel.Error, Message = "ImportUilmFile: File data is null with the file Id: {FileId}")]
        private static partial void LogFileNotFound(ILogger logger, string fileId);

        [LoggerMessage(Level = LogLevel.Error, Message = "GetFileStream: Download failed with status {StatusCode} for FileId {FileId}")]
        private static partial void LogDownloadFailedStatus(ILogger logger, int statusCode, string? fileId);

        [LoggerMessage(Level = LogLevel.Error, Message = "GetFileStream: Download failed for FileId {FileId}")]
        private static partial void LogDownloadFailed(ILogger logger, Exception exception, string? fileId);

        [LoggerMessage(Level = LogLevel.Warning, Message = "ImportUilmFile: FileId {FileId} is larger than {MaxBytes} bytes")]
        private static partial void LogFileTooLarge(ILogger logger, string fileId, long maxBytes);

        /// <summary>The file's metadata, or null (logged) when Storage has no such file for this tenant.</summary>
        public static async Task<FileResponse?> GetMetadataAsync(IStorageDriverService storage, string fileId, ILogger logger)
        {
            var file = await storage.GetUrlForDownloadFileAsync(new GetFileRequest { FileId = fileId }).ConfigureAwait(false);
            if (file is null || string.IsNullOrEmpty(file.Url))
            {
                LogFileNotFound(logger, fileId);
                return null;
            }
            return file;
        }

        [LoggerMessage(Level = LogLevel.Warning, Message = "ImportUilmFile: FileId {FileId} refused with {Code}")]
        private static partial void LogRefused(ILogger logger, string? fileId, string code);

        /// <summary>
        /// Downloads the file with the <see cref="HttpClientName"/> client and parses it as it arrives (spec #305 §6.8),
        /// hashing the bytes while reading; nothing holds the whole file. <c>FILE_TOO_LARGE</c> (413) when the declared,
        /// announced or read size passes <paramref name="maxBytes"/>; <c>FILE_DOWNLOAD_FAILED</c> (502) when the download
        /// fails or passes its deadline (which covers the body); a refused file is its parse error with its problems. An XLF
        /// file is read with its review's <paramref name="xlf"/> options. With <paramref name="projectCultures"/>, cultures
        /// the project does not have are not read (only listed); null reads every culture.
        /// </summary>
        public static async Task<UilmImportFile> ReadAsync(
            IHttpClientFactory httpClientFactory, FileResponse file, ILogger logger,
            long maxBytes = UilmImportLimits.MaxFileBytes, TimeSpan? timeout = null, CancellationToken cancellationToken = default,
            UilmImportXlfOptions? xlf = null, IReadOnlyCollection<string>? projectCultures = null)
        {
            ArgumentNullException.ThrowIfNull(file);
            if (file.SizeInBytes > maxBytes)
            {
                LogFileTooLarge(logger, file.ItemId, maxBytes);
                return UilmImportFile.Failed(UilmImportErrorCodes.FileTooLarge, 413, file);
            }

            using var httpClient = httpClientFactory.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, file.Url);
            request.Headers.Add("X-Blocks-Key", BlocksContext.GetContext()?.TenantId);

            // The client's timeout ends with the headers; this one also covers reading (and parsing) the body.
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(timeout ?? UilmImportLimits.DownloadTimeout);
            try
            {
                using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    LogDownloadFailedStatus(logger, (int)response.StatusCode, file.ItemId);
                    return UilmImportFile.Failed(UilmImportErrorCodes.FileDownloadFailed, 502, file);
                }

                if (response.Content.Headers.ContentLength > maxBytes)
                {
                    LogFileTooLarge(logger, file.ItemId, maxBytes);
                    return UilmImportFile.Failed(UilmImportErrorCodes.FileTooLarge, 413, file);
                }

                var body = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
                await using var bodyScope = body.ConfigureAwait(false);
                var hashing = new UilmImportHashingStream(body, maxBytes, deadline.Token);
                await using var hashingScope = hashing.ConfigureAwait(false);
                var parsed = await UilmImportStreamParser.ParseAsync(hashing, file.Name, deadline.Token, xlf, projectCultures).ConfigureAwait(false);
                var hash = await hashing.FinishAsync(deadline.Token).ConfigureAwait(false);
                return new UilmImportFile { File = file, Parsed = parsed, Hash = hash };
            }
            catch (UilmImportException ex)
            {
                if (ex.Code == UilmImportErrorCodes.FileTooLarge)
                {
                    LogFileTooLarge(logger, file.ItemId, maxBytes);
                }
                else
                {
                    LogRefused(logger, file.ItemId, ex.Code);
                }
                return new UilmImportFile { ErrorCode = ex.Code, StatusCode = ex.StatusCode, File = file, Problems = ex.Problems, Refusal = ex };
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The caller stopped (a cancelled request or a stopping worker): not a failed download.
                throw;
            }
            catch (HttpRequestException ex)
            {
                LogDownloadFailed(logger, ex, file.ItemId);
                return UilmImportFile.Failed(UilmImportErrorCodes.FileDownloadFailed, 502, file);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException)
            {
                // A cancellation is the client's or the download's timeout; an IOException a broken body.
                LogDownloadFailed(logger, ex, file.ItemId);
                return UilmImportFile.Failed(UilmImportErrorCodes.FileDownloadFailed, 502, file);
            }
        }

        /// <summary>
        /// Downloads the file as <see cref="ReadAsync"/> does (the <see cref="HttpClientName"/> client, a deadline over the
        /// body, <c>FILE_TOO_LARGE</c> as soon as the declared, announced or read size passes <paramref name="maxBytes"/>,
        /// <c>FILE_DOWNLOAD_FAILED</c> for a failed or late download) into one temporary file readable by this process's
        /// user only and deleted when closed. Returns the file positioned at 0, or the error code.
        /// </summary>
        public static async Task<(FileStream? File, string? ErrorCode)> SpoolAsync(
            IHttpClientFactory httpClientFactory, FileResponse file, ILogger logger,
            long maxBytes = UilmImportLimits.MaxFileBytes, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(file);
            if (file.SizeInBytes > maxBytes)
            {
                LogFileTooLarge(logger, file.ItemId, maxBytes);
                return (null, UilmImportErrorCodes.FileTooLarge);
            }

            using var httpClient = httpClientFactory.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, file.Url);
            request.Headers.Add("X-Blocks-Key", BlocksContext.GetContext()?.TenantId);

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(timeout ?? UilmImportLimits.DownloadTimeout);
            FileStream? spool = null;
            try
            {
                using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    LogDownloadFailedStatus(logger, (int)response.StatusCode, file.ItemId);
                    return (null, UilmImportErrorCodes.FileDownloadFailed);
                }

                if (response.Content.Headers.ContentLength > maxBytes)
                {
                    LogFileTooLarge(logger, file.ItemId, maxBytes);
                    return (null, UilmImportErrorCodes.FileTooLarge);
                }

                var body = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
                await using var bodyScope = body.ConfigureAwait(false);
                var bounded = new UilmImportHashingStream(body, maxBytes, deadline.Token);
                await using var boundedScope = bounded.ConfigureAwait(false);
                spool = CreateSpoolFile();
                await bounded.CopyToAsync(spool, deadline.Token).ConfigureAwait(false);
                spool.Position = 0;
                var done = spool;
                spool = null;
                return (done, null);
            }
            catch (UilmImportException ex) when (ex.Code == UilmImportErrorCodes.FileTooLarge)
            {
                LogFileTooLarge(logger, file.ItemId, maxBytes);
                return (null, UilmImportErrorCodes.FileTooLarge);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
            {
                LogDownloadFailed(logger, ex, file.ItemId);
                return (null, UilmImportErrorCodes.FileDownloadFailed);
            }
            finally
            {
                if (spool is not null)
                {
                    await spool.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        /// <summary>The prefix of the temporary file a download is spooled to.</summary>
        internal const string SpoolFilePrefix = "blocks-uilm-download-";

        /// <summary>A new temporary file, readable and writable by this process's user only, deleted when closed.</summary>
        private static FileStream CreateSpoolFile()
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.ReadWrite,
                Share = FileShare.None,
                BufferSize = 81920,
                Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose,
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }
            return new FileStream(Path.Combine(Path.GetTempPath(), $"{SpoolFilePrefix}{Guid.NewGuid():N}.tmp"), options);
        }
    }
}
