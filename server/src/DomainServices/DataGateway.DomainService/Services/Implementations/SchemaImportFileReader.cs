using DataGateway.DomainService.Models.Import;
using DomainService.Storage;
using Microsoft.Extensions.Logging;
using Storage.DomainService.Services;

namespace DataGateway.DomainService.Services;

/// <summary>Reads an import file from the caller's project storage (Api: the request's project; worker: the event's).</summary>
public interface ISchemaImportFileReader
{
    /// <summary>
    /// The file's bytes, at most <see cref="SchemaImportFileReader.MaxFileBytes"/>. Throws
    /// <see cref="SchemaImportFileException"/> with <c>FILE_NOT_FOUND</c> (also for another project's file) or
    /// <c>FILE_TOO_LARGE</c>; storage and network failures propagate as they are.
    /// </summary>
    Task<byte[]> ReadAsync(string fileId, CancellationToken cancellationToken = default);
}

/// <summary>A file the import cannot read: its <see cref="Code"/> is the response message, <see cref="StatusCode"/> its HTTP status.</summary>
public sealed class SchemaImportFileException(string code, int statusCode) : Exception(code)
{
    public string Code { get; } = code;
    public int StatusCode { get; } = statusCode;
}

public class SchemaImportFileReader : ISchemaImportFileReader
{
    /// <summary>The largest import file read: 5 MB.</summary>
    public const int MaxFileBytes = 5 * 1024 * 1024;

    private readonly IFileManagementService _fileManagementService;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<SchemaImportFileReader> _logger;

    public SchemaImportFileReader(IFileManagementService fileManagementService, IHttpClientFactory httpClientFactory, ILogger<SchemaImportFileReader> logger)
    {
        _fileManagementService = fileManagementService;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public Task<byte[]> ReadAsync(string fileId, CancellationToken cancellationToken = default) =>
        ReadAsync(fileId, MaxFileBytes, "Schema import", cancellationToken);

    /// <summary>
    /// The file's record as Storage answers it for the caller, without its content: missing, another project's or not
    /// downloadable by the caller is <c>FILE_NOT_FOUND</c>, a stored size over <paramref name="maxBytes"/> is
    /// <c>FILE_TOO_LARGE</c>.
    /// </summary>
    internal async Task<FileResponse> GetFileAsync(string fileId, long maxBytes, string label)
    {
        // Storage resolves the file in the caller's project and checks its Download permission; a missing file or one
        // of another project comes back without a URL.
        var file = await _fileManagementService.GetUrlForDownloadFileAsync(new GetFileRequest { FileId = fileId });
        if (file is null || string.IsNullOrEmpty(file.Url))
        {
            _logger.LogWarning("{Label}: file not found for fileId={FileId}", label, fileId);
            throw new SchemaImportFileException(SchemaImportErrorCode.FileNotFound, 404);
        }

        if (file.SizeInBytes > maxBytes)
            throw TooLarge(label, fileId, file.SizeInBytes);
        return file;
    }

    /// <summary>The file's bytes, read only up to one byte past <paramref name="maxBytes"/>.</summary>
    internal async Task<byte[]> ReadAsync(string fileId, long maxBytes, string label, CancellationToken cancellationToken)
    {
        var file = await GetFileAsync(fileId, maxBytes, label);

        var httpClient = _httpClientFactory.CreateClient();
        using var response = await httpClient.GetAsync(file.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is { } length && length > maxBytes)
            throw TooLarge(label, fileId, length);

        // Read at most one byte past the limit, so a file without a (true) length is still cut off.
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > maxBytes)
                throw TooLarge(label, fileId, buffer.Length);
        }

        _logger.LogInformation("{Label}: read {Bytes} bytes for fileId={FileId}", label, buffer.Length, fileId);
        return buffer.ToArray();
    }

    private SchemaImportFileException TooLarge(string label, string fileId, long bytes)
    {
        _logger.LogWarning("{Label}: file too large for fileId={FileId} ({Bytes} bytes)", label, fileId, bytes);
        return new SchemaImportFileException(SchemaImportErrorCode.FileTooLarge, 413);
    }
}
