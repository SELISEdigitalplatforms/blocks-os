using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Services;
using DomainService.Storage;
using Storage.DomainService.Services;

namespace Data.Worker.Consumers.Schemas;

/// <summary>
/// Uploads a schema data export file to the project's storage under the export's file id (spec #345 §6.5), the way
/// <c>TransferFileStore</c> does (decision 258-D35): a pre-signed URL without a declared size, a PUT of the temp file as a
/// stream with exactly the response's <c>RequiredHeaders</c>, and <c>CompleteUploadAsync</c> when storage asks for it,
/// where only <c>Verified</c> counts. Any failure after the URL was issued deletes the issued file (best effort).
/// </summary>
public sealed partial class SchemaDataExportUploader(
    IFileManagementService files,
    IHttpClientFactory httpClientFactory,
    ILogger<SchemaDataExportUploader> logger)
{
    public const string HttpClientName = "schema-data-export-upload";
    /// <summary>Timeout of the PUT of one export file.</summary>
    public static readonly TimeSpan PutTimeout = TimeSpan.FromMinutes(30);
    public const string Report = "Schema Data Export";

    /// <summary>True when the file is stored (and verified, where storage verifies uploads).</summary>
    public async Task<bool> UploadAsync(string fileId, SchemaDataExportFile file, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileId);
        ArgumentNullException.ThrowIfNull(file);

        var issued = false;
        var storedId = fileId;
        try
        {
            // No SizeInBytes: the size limit applies only where storage checks it itself (Rule 18).
            var upload = await files.GetPerSignedUrlForUploadAsync(new GetPreSignedUrlForUploadRequest
            {
                ItemId = fileId,
                Name = file.FileName,
                ParentDirectoryId = string.Empty,
                ModuleName = ModuleName.DataGateway,
                Tags = "[\"File\"]",
                // Storage reads MetaData as Dictionary<string, MetaValue> ({ Type, Value }), as for the schema export.
                MetaData = JsonSerializer.Serialize(new Dictionary<string, MetaValue>
                {
                    ["FileName"] = new() { Type = "String", Value = file.FileName },
                    ["Report"] = new() { Type = "String", Value = Report },
                }),
            }).ConfigureAwait(false);
            if (upload is null || !upload.IsSuccess || string.IsNullOrEmpty(upload.UploadUrl))
            {
                LogFailed(logger, fileId, "no upload URL");
                return false;
            }

            issued = true;
            if (!string.IsNullOrEmpty(upload.FileId)) storedId = upload.FileId;

            await using (var content = file.OpenRead())
            {
                using var request = PutRequest(upload, content, file.Length);
                using var response = await httpClientFactory.CreateClient(HttpClientName).SendAsync(request, ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    LogFailed(logger, storedId, $"PUT {(int)response.StatusCode}");
                    await DeleteQuietlyAsync(storedId).ConfigureAwait(false);
                    return false;
                }
            }

            if (upload.UploadCompletionRequired)
            {
                var completion = await files.CompleteUploadAsync(new CompleteUploadRequest
                {
                    FileId = storedId,
                    FileVersionId = upload.FileVersionId ?? string.Empty,
                }).ConfigureAwait(false);
                if (completion?.VerificationStatus != FileVerificationStatus.Verified)
                {
                    LogFailed(logger, storedId, $"completion {completion?.VerificationStatus}");
                    await DeleteQuietlyAsync(storedId).ConfigureAwait(false);
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            LogFailed(logger, storedId, ex.GetType().Name);
            // Also on cancellation: an issued file never stays behind half written.
            if (issued) await DeleteQuietlyAsync(storedId).ConfigureAwait(false);
            if (ex is OperationCanceledException && ct.IsCancellationRequested)
                throw;
            return false;
        }
    }

    [SuppressMessage("Design", "CA1031", Justification = "Cleanup after a failed upload is best effort; a failure is logged.")]
    private async Task DeleteQuietlyAsync(string fileId)
    {
        try
        {
            await files.DeleteFileForDirectoryCascadeAsync(new DeleteFileRequest { FileId = fileId, Permanent = true }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogFailed(logger, fileId, "delete " + ex.GetType().Name);
        }
    }

    /// <summary>A PUT of <paramref name="content"/> with its length and exactly the upload's required headers.</summary>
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Schema data export file {FileId} could not be stored: {Failure}")]
    private static partial void LogFailed(ILogger logger, string fileId, string failure);
}
