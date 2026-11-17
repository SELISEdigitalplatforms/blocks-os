using AliasTable;

namespace AliasTable.Tests;

/// <summary>The real endpoint snapshot of the repo (the parity test's input), so a table is checked against what the Api must serve.</summary>
public static class SnapshotFixture
{
    private static readonly Lazy<IReadOnlyList<SnapshotEndpoint>> _all = new(Load);

    public static IReadOnlyList<SnapshotEndpoint> All => _all.Value;

    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "server", "tests", "Api.Tests", "Parity", "snapshot")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("repo root not found above " + AppContext.BaseDirectory);
    }

    private static IReadOnlyList<SnapshotEndpoint> Load()
        => SnapshotReader.ReadDirectory(Path.Combine(RepoRoot(), "server", "tests", "Api.Tests", "Parity", "snapshot"));
}
