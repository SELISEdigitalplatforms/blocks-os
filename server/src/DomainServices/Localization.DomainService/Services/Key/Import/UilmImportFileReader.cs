using Blocks.Genesis;
using DomainService.Storage;
using Microsoft.Extensions.Logging;
using StorageDriver;

namespace Localization.DomainService.Services.Import
{
    /// <summary>An import file read from Storage: its metadata and bytes, or the error code of why it could not be read.</summary>
    internal sealed class UilmImportFile
    {
        public FileResponse? File { get; init; }
        public byte[]? Bytes { get; init; }
        public string? ErrorCode { get; init; }
        public int StatusCode { get; init; } = 200;

        public static UilmImportFile Failed(string code, int statusCode, FileResponse? file = null) =>
            new() { ErrorCode = code, StatusCode = statusCode, File = file };
    }

    /// <summary>Reads an import file from the caller's tenant Storage, never more than the size limit.</summary>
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

        /// <summary>
        /// Downloads the file with the <see cref="HttpClientName"/> client. <c>FILE_TOO_LARGE</c> (413) beyond
        /// <paramref name="maxBytes"/>, read at most one chunk past it; <c>FILE_DOWNLOAD_FAILED</c> (502) when the download
        /// fails or times out.
        /// </summary>
        public static async Task<UilmImportFile> DownloadAsync(IHttpClientFactory httpClientFactory, FileResponse file, ILogger logger, long maxBytes = UilmImportLimits.MaxFileBytes, TimeSpan? timeout = null)
        {
            if (file.SizeInBytes > maxBytes)
            {
                LogFileTooLarge(logger, file.ItemId, maxBytes);
                return UilmImportFile.Failed(UilmImportErrorCodes.FileTooLarge, 413, file);
            }

            using var httpClient = httpClientFactory.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, file.Url);
            request.Headers.Add("X-Blocks-Key", BlocksContext.GetContext()?.TenantId);

            // The client's timeout ends with the headers; this one also covers reading the body.
            using var deadline = new CancellationTokenSource(timeout ?? UilmImportLimits.DownloadTimeout);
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

                var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
                await using var streamScope = stream.ConfigureAwait(false);
                using var buffer = new MemoryStream();
                var chunk = new byte[81920];
                int read;
                while ((read = await stream.ReadAsync(chunk, deadline.Token).ConfigureAwait(false)) > 0)
                {
                    await buffer.WriteAsync(chunk.AsMemory(0, read)).ConfigureAwait(false);
                    if (buffer.Length > maxBytes)
                    {
                        LogFileTooLarge(logger, file.ItemId, maxBytes);
                        return UilmImportFile.Failed(UilmImportErrorCodes.FileTooLarge, 413, file);
                    }
                }

                return new UilmImportFile { File = file, Bytes = buffer.ToArray() };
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
    }
}
