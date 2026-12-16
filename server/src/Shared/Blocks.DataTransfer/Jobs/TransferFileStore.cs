using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
using System.Text.Json;
using Blocks.Genesis.Entities.Data;
using DomainService.Storage;
using Blocks.DataTransfer.Internal;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Storage.DomainService.Services;

namespace Blocks.DataTransfer.Jobs;

/// <summary>
/// The area files in project storage, always Private and as the current user: saves an export file (as UilmFileUploader
/// does: a pre-signed upload URL, a PUT with exactly the response's <c>RequiredHeaders</c>, and <c>CompleteUploadAsync</c>
/// when completion is required), issues the upload of an import file and reads it back.
/// </summary>
public interface ITransferFileStore
{
    /// <summary>
    /// The new file id, or null when the save failed (an issued file is deleted, best effort). The file goes in
    /// <paramref name="folder"/> under Cloud &gt; Default (created when missing), or Cloud &gt; Default itself.
    /// </summary>
    Task<string?> SaveAsync(Stream content, long length, string fileName, string? folder, CancellationToken ct);

    /// <summary>A Private upload of an import file in <paramref name="folder"/> (as <see cref="SaveAsync"/>); <c>STORAGE_FAILED</c> when Storage gives no URL.</summary>
    Task<TransferUpload> CreateUploadAsync(string fileName, string? folder, CancellationToken ct);

    /// <summary>
    /// The bytes of a file the caller may download in this project, at most <paramref name="maxBytes"/>. Completes the
    /// upload first when <paramref name="fileVersionId"/> is given. <c>FILE_NOT_FOUND</c> (404) for a missing, foreign or
    /// forbidden file, <c>FILE_TOO_LARGE</c> (413) above the limit.
    /// </summary>
    Task<byte[]> ReadAsync(string fileId, string? fileVersionId, long maxBytes, CancellationToken ct);

    /// <summary>True when the file is gone (a file that does not exist counts).</summary>
    Task<bool> DeleteAsync(string fileId);
}

public sealed partial class TransferFileStore(
    IFileManagementService files,
    IFileDirectoryManagementService directories,
    IFileDirectoryRepository directoryRepository,
    IHttpClientFactory httpClientFactory,
    ILogger<TransferFileStore> logger) : ITransferFileStore
{
    public const string HttpClientName = "data-transfer-upload";

    public async Task<string?> SaveAsync(Stream content, long length, string fileName, string? folder, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        var fileId = Guid.NewGuid().ToString();
        var issued = false;
        try
        {
            var upload = await IssueAsync(fileId, fileName, folder, "Data transfer export", ct).ConfigureAwait(false);
            if (upload is null || !upload.IsSuccess || string.IsNullOrEmpty(upload.UploadUrl))
            {
                LogFailed(logger, fileId, "no upload URL");
                return null;
            }

            issued = true;
            if (!string.IsNullOrEmpty(upload.FileId)) fileId = upload.FileId;

            using var request = PutRequest(upload, content, length);
            using var response = await httpClientFactory.CreateClient(HttpClientName).SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                LogFailed(logger, fileId, $"PUT {(int)response.StatusCode}");
                await DeleteQuietlyAsync(fileId).ConfigureAwait(false);
                return null;
            }

            if (upload.UploadCompletionRequired)
            {
                var completion = await files.CompleteUploadAsync(new CompleteUploadRequest
                {
                    FileId = fileId,
                    FileVersionId = upload.FileVersionId ?? string.Empty,
                }).ConfigureAwait(false);
                if (completion?.VerificationStatus != FileVerificationStatus.Verified)
                {
                    LogFailed(logger, fileId, $"completion {completion?.VerificationStatus}");
                    await DeleteQuietlyAsync(fileId).ConfigureAwait(false);
                    return null;
                }
            }

            return fileId;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogFailed(logger, fileId, ex.GetType().Name);
            if (issued) await DeleteQuietlyAsync(fileId).ConfigureAwait(false);
            return null;
        }
    }

    public async Task<TransferUpload> CreateUploadAsync(string fileName, string? folder, CancellationToken ct)
    {
        var upload = await IssueAsync(Guid.NewGuid().ToString(), fileName, folder, "Data transfer import", ct).ConfigureAwait(false);
        if (upload is null || !upload.IsSuccess || string.IsNullOrEmpty(upload.UploadUrl) || string.IsNullOrEmpty(upload.FileId))
        {
            throw new DataTransferException(DataTransferCodes.StorageFailed, StatusCodes.Status502BadGateway);
        }

        return new TransferUpload
        {
            FileId = upload.FileId,
            UploadUrl = upload.UploadUrl,
            Headers = upload.RequiredHeaders ?? [],
            FileVersionId = upload.UploadCompletionRequired ? upload.FileVersionId : null,
        };
    }

    public async Task<byte[]> ReadAsync(string fileId, string? fileVersionId, long maxBytes, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(fileId)) throw Errors.FileRequired();
        if (!string.IsNullOrWhiteSpace(fileVersionId))
        {
            // Storage answers an upload completed before (or one that needs none) as not found: the read below decides.
            await files.CompleteUploadAsync(new CompleteUploadRequest { FileId = fileId, FileVersionId = fileVersionId }).ConfigureAwait(false);
        }

        // Storage resolves the file in the caller's project and checks Download: a missing, foreign or forbidden file has no URL.
        var file = await files.GetUrlForDownloadFileAsync(new GetFileRequest { FileId = fileId }).ConfigureAwait(false);
        if (file is null || string.IsNullOrEmpty(file.Url)) throw Errors.FileNotFound();
        if (file.SizeInBytes > maxBytes) throw Errors.FileTooLarge(maxBytes, file.SizeInBytes);

        using var response = await httpClientFactory.CreateClient(HttpClientName)
            .GetAsync(new Uri(file.Url), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw Errors.FileNotFound();
        if (response.Content.Headers.ContentLength is { } declared && declared > maxBytes) throw Errors.FileTooLarge(maxBytes, declared);

        // Never more than one byte past the limit, whatever the length header says.
        var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var _ = stream.ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            await buffer.WriteAsync(chunk.AsMemory(0, read), ct).ConfigureAwait(false);
            if (buffer.Length > maxBytes) throw Errors.FileTooLarge(maxBytes);
        }

        return buffer.ToArray();
    }

    /// <summary>A Private pre-signed upload in the folder (Cloud &gt; Default when none or not found).</summary>
    private async Task<GetPreSignedUrlForUploadResponse?> IssueAsync(string fileId, string fileName, string? folder, string report, CancellationToken ct)
    {
        var folderId = await FolderIdAsync(folder, ct).ConfigureAwait(false);
        return await files.GetPerSignedUrlForUploadAsync(new GetPreSignedUrlForUploadRequest
        {
            ItemId = fileId,
            Name = fileName,
            AccessModifier = "Private",
            // The area's folder; without one, Storage puts the file in the module's default folder. Default_Cloud
            // is Cloud > Default, the console's own files (as the Storage page's uploads).
            ParentDirectoryId = folderId ?? string.Empty,
            ModuleName = ModuleName.Default_Cloud,
            Tags = "[\"File\"]",
            // Storage reads MetaData as Dictionary<string, MetaValue>: each value is { Type, Value }, as in
            // SchemaExportEventConsumer. A plain string value makes Storage throw before any URL is issued.
            MetaData = JsonSerializer.Serialize(new Dictionary<string, MetaValue>
            {
                ["FileName"] = new() { Type = "String", Value = fileName },
                ["Report"] = new() { Type = "String", Value = report },
            }),
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// The id of the area's folder under Cloud &gt; Default, created on first use (as the current user, with Edit on
    /// Cloud &gt; Default, which the upload needs anyway). Null when the area has no folder or it can't be found or
    /// made: the file then goes in Cloud &gt; Default.
    /// </summary>
    [SuppressMessage("Design", "CA1031", Justification = "A missing folder must not fail the export; the file goes in Cloud > Default.")]
    private async Task<string?> FolderIdAsync(string? name, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        try
        {
            var parent = await directories.GetDefaultDirectoryByModuleNameAsync(nameof(ModuleName.Default_Cloud), ct).ConfigureAwait(false);
            if (parent is null) return null;
            if (await FindChildAsync(parent.ItemId, name, ct).ConfigureAwait(false) is { } found) return found;

            var created = await directories.CreateDirectoryAsync(name, parent.ItemId, configurationName: parent.ConfigurationName, cancellationToken: ct)
                .ConfigureAwait(false);
            if (created.IsSuccess) return created.DirectoryId;

            // NameConflict: another job made it at the same moment.
            var again = await FindChildAsync(parent.ItemId, name, ct).ConfigureAwait(false);
            if (again is null) LogFolder(logger, name, created.Status.ToString());
            return again;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogFolder(logger, name, ex.GetType().Name);
            return null;
        }
    }

    private async Task<string?> FindChildAsync(string parentId, string name, CancellationToken ct)
    {
        var children = await directoryRepository.FindChildrenAsync(parentId, null, null, 50, name, ct).ConfigureAwait(false);
        return children.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase))?.ItemId;
    }

    public async Task<bool> DeleteAsync(string fileId)
    {
        var result = await files.DeleteFileForDirectoryCascadeAsync(new DeleteFileRequest { FileId = fileId, Permanent = true })
            .ConfigureAwait(false);
        return result is not null && (result.IsSuccess || (result.Errors?.ContainsKey("file_not_found") ?? false));
    }

    [SuppressMessage("Design", "CA1031", Justification = "Cleanup after a failed upload is best effort; a failure is logged.")]
    private async Task DeleteQuietlyAsync(string fileId)
    {
        try
        {
            await DeleteAsync(fileId).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogFailed(logger, fileId, "delete " + ex.GetType().Name);
        }
    }

    internal static HttpRequestMessage PutRequest(GetPreSignedUrlForUploadResponse upload, Stream content, long length)
    {
        var body = new StreamContent(content);
        body.Headers.ContentLength = length;
        var request = new HttpRequestMessage(HttpMethod.Put, upload.UploadUrl) { Content = body };
        foreach (var (name, value) in upload.RequiredHeaders ?? [])
        {
            if (!request.Headers.TryAddWithoutValidation(name, value))
            {
                body.Headers.Remove(name);
                body.Headers.TryAddWithoutValidation(name, value);
            }
        }

        return request;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Data transfer export file {FileId} could not be saved: {Failure}")]
    private static partial void LogFailed(ILogger logger, string fileId, string failure);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Data transfer folder {Folder} could not be found or made ({Failure}); the file goes in Cloud > Default.")]
    private static partial void LogFolder(ILogger logger, string folder, string failure);
}

/// <summary>Where the browser PUTs an import file: exactly these headers; then <see cref="FileVersionId"/> goes with the preview when set.</summary>
public sealed class TransferUpload
{
    public string FileId { get; set; } = string.Empty;

    [SuppressMessage("Design", "CA1056", Justification = "Storage's pre-signed URL, passed to the browser byte for byte.")]
    public string UploadUrl { get; set; } = string.Empty;

    public IReadOnlyDictionary<string, string> Headers { get; set; } = new Dictionary<string, string>();

    /// <summary>Set when Storage needs the upload completed: the preview completes it.</summary>
    public string? FileVersionId { get; set; }
}
