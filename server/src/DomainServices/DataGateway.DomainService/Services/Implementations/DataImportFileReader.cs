using Microsoft.Extensions.Logging;
using Storage.DomainService.Services;

namespace DataGateway.DomainService.Services;

/// <summary>
/// Reads a data import file (spec #385) from the caller's project storage, as the schema import reads its file but up to
/// <see cref="MaxFileBytes"/>. Failures are <see cref="SchemaImportFileException"/> with <c>FILE_NOT_FOUND</c> (also for
/// another project's file, one the caller may not download, or one Storage has not verified) or <c>FILE_TOO_LARGE</c>.
/// </summary>
public interface IDataImportFileReader
{
    /// <summary>The endpoint's check: the file's stored size, read from its record only (the content is not downloaded).</summary>
    Task<long> CheckAsync(string fileId);

    /// <summary>The job's read: the file's bytes, never more than <see cref="DataImportFileReader.MaxFileBytes"/> + 1 read.</summary>
    Task<byte[]> ReadAsync(string fileId, CancellationToken cancellationToken = default);
}

public sealed class DataImportFileReader : IDataImportFileReader
{
    /// <summary>The largest data import file: 10 MB (10,485,760 bytes), the REST API's request-body limit (362-D10).</summary>
    public const long MaxFileBytes = 10_485_760;

    private const string Label = "Data import";

    private readonly SchemaImportFileReader _reader;

    public DataImportFileReader(IFileManagementService fileManagementService, IHttpClientFactory httpClientFactory, ILoggerFactory loggerFactory)
    {
        _reader = new SchemaImportFileReader(fileManagementService, httpClientFactory, loggerFactory.CreateLogger<SchemaImportFileReader>());
    }

    public async Task<long> CheckAsync(string fileId) => (await _reader.GetFileAsync(fileId, MaxFileBytes, Label)).SizeInBytes;

    public Task<byte[]> ReadAsync(string fileId, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync(fileId, MaxFileBytes, Label, cancellationToken);
}
