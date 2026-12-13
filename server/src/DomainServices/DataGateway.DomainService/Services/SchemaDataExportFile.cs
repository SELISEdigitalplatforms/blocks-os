namespace DataGateway.DomainService.Services;

/// <summary>
/// A built schema data export: the final temp file and what the notification and audit record say about it. Disposing it
/// deletes the temp file (spec #345 P5).
/// </summary>
public sealed class SchemaDataExportFile : IDisposable
{
    public SchemaDataExportFile(string path, string fileName, long length, long recordCount, IReadOnlyList<string> piiFieldsOmitted)
    {
        Path = path;
        FileName = fileName;
        Length = length;
        RecordCount = recordCount;
        PiiFieldsOmitted = piiFieldsOmitted;
    }

    /// <summary>The temp file on local disk.</summary>
    public string Path { get; }

    /// <summary>The name it is stored under: <c>&lt;schemaName&gt;_data_&lt;yyyyMMddHHmmss&gt;.json</c>.</summary>
    public string FileName { get; }

    public long Length { get; }

    public long RecordCount { get; }

    public IReadOnlyList<string> PiiFieldsOmitted { get; }

    /// <summary>The file for the upload, read as a stream.</summary>
    public FileStream OpenRead() =>
        new(Path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);

    public void Dispose() => SchemaDataExportTempFiles.Delete(Path);
}

/// <summary>Deletes the export's temp files; a file that cannot be deleted is left to the OS temp cleanup.</summary>
internal static class SchemaDataExportTempFiles
{
    public static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left to the OS temp cleanup.
        }
    }
}
