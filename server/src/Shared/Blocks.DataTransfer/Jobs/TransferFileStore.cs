using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
using System.Text.Json;
using Blocks.Genesis.Entities.Data;
using DomainService.Storage;
using Microsoft.Extensions.Logging;
using Storage.DomainService.Services;

namespace Blocks.DataTransfer.Jobs;

/// <summary>
/// Saves an export file to project storage as the current user (as UilmFileUploader does): a pre-signed upload URL,
/// a PUT with exactly the response's <c>RequiredHeaders</c>, and <c>CompleteUploadAsync</c> when completion is
/// required. Deletes files for the cleanup.
/// </summary>
public interface ITransferFileStore
{
    /// <summary>The new file id, or null when the save failed (an issued file is deleted, best effort).</summary>
    Task<string?> SaveAsync(Stream content, long length, string fileName, CancellationToken ct);

    /// <summary>True when the file is gone (a file that does not exist counts).</summary>
    Task<bool> DeleteAsync(string fileId);
}

public sealed partial class TransferFileStore(
    IFileManagementService files,
    IHttpClientFactory httpClientFactory,
    ILogger<TransferFileStore> logger) : ITransferFileStore
{
    public const string HttpClientName = "data-transfer-upload";

    public async Task<string?> SaveAsync(Stream content, long length, string fileName, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        var fileId = Guid.NewGuid().ToString();
        var issued = false;
        try
        {
            var upload = await files.GetPerSignedUrlForUploadAsync(new GetPreSignedUrlForUploadRequest
            {
                ItemId = fileId,
                Name = fileName,
                // No folder id: Storage puts the file in the module's default folder. Default_Cloud is Cloud > Default,
                // the console's own files (as the Storage page's uploads); the request's default is Construct > Default.
                ParentDirectoryId = string.Empty,
                ModuleName = ModuleName.Default_Cloud,
                Tags = "[\"File\"]",
                // Storage reads MetaData as Dictionary<string, MetaValue>: each value is { Type, Value }, as in
                // SchemaExportEventConsumer. A plain string value makes Storage throw before any URL is issued.
                MetaData = JsonSerializer.Serialize(new Dictionary<string, MetaValue>
                {
                    ["FileName"] = new() { Type = "String", Value = fileName },
                    ["Report"] = new() { Type = "String", Value = "Data transfer export" },
                }),
            }).ConfigureAwait(false);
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
}
