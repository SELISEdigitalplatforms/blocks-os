namespace DataGateway.DomainService.Services;

/// <summary>
/// A built schema data export: the final temp file and what the notification and audit record say about it. Disposing it
/// deletes the temp file (spec #345 P5).
/// </summary>
public sealed class SchemaDataExportFile : IDisposable
{
    /// <param name="ownedDirectory">The job's private temp directory holding the file, deleted with it; null when the
    /// file is not in a directory of its own.</param>
    public SchemaDataExportFile(string path, string fileName, long length, long recordCount, IReadOnlyList<string> piiFieldsOmitted,
        string? ownedDirectory = null)
    {
        _ownedDirectory = ownedDirectory;
        Path = path;
        FileName = fileName;
        Length = length;
        RecordCount = recordCount;
        PiiFieldsOmitted = piiFieldsOmitted;
    }

    private readonly string? _ownedDirectory;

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

    public void Dispose()
    {
        SchemaDataExportTempFiles.Delete(Path);
        if (_ownedDirectory is not null)
            SchemaDataExportTempFiles.DeleteDirectory(_ownedDirectory);
    }
}

/// <summary>Deletes the export's temp files; a file that cannot be deleted is left to the OS temp cleanup.</summary>
internal static class SchemaDataExportTempFiles
{
    private const string Prefix = "blocks-schema-data-export-";

    /// <summary>
    /// A new directory for one job, readable, writable and listable by the process's user only (0700 outside Windows;
    /// on Windows the user's temp folder is private already). Under <paramref name="root"/> when given, else in the
    /// system's temp location.
    /// </summary>
    public static string CreateJobDirectory(string? root)
    {
        if (root is null)
            return Directory.CreateTempSubdirectory(Prefix).FullName;

        var path = System.IO.Path.Combine(root, Prefix + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(path);
        else
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    public static void DeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left to the OS temp cleanup.
        }
    }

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
