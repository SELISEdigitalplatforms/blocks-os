namespace Api.Tests;

/// <summary>Paths in the repository and in the test output folder.</summary>
public static class RepoPaths
{
    /// <summary>The <c>server</c> folder (the one holding <c>Blocks.slnx</c>).</summary>
    public static string Server { get; } = FindServer();

    public static string ApiProject => Path.Combine(Server, "src", "Hosts", "Api");

    /// <summary>A file copied to the test output folder (Parity/**, config-keys.json).</summary>
    public static string Output(params string[] parts) => Path.Combine([AppContext.BaseDirectory, .. parts]);

    private static string FindServer()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Blocks.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("server/Blocks.slnx not found above the test output folder.");
    }
}
