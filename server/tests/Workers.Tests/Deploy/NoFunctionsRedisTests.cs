using FluentAssertions;

namespace Workers.Tests.Deploy;

/// <summary>
/// OS writes nothing to the functions Redis (user decision 2026-12-12): Blocks actions for functions, the settings change
/// signal and the Playground runs are the blocks-functions service's. Guards against the inbox or change-stream writes
/// (or their writer login setting) coming back.
/// </summary>
public sealed class NoFunctionsRedisTests
{
    private static readonly string[] Forbidden = ["fn:{", "WriterConnectionString", "StreamAddAsync"];

    [Fact]
    public void Os_server_code_and_settings_name_no_functions_Redis_key_or_writer_login()
    {
        var src = Path.Combine(DeployImageTests.RepoRootPath(), "server", "src");
        var hits = Directory.EnumerateFiles(src, "*.*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".cs", StringComparison.Ordinal) || path.EndsWith(".json", StringComparison.Ordinal))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(path => Forbidden.Where(File.ReadAllText(path).Contains).Select(word => $"{Path.GetRelativePath(src, path)}: {word}"))
            .ToList();

        hits.Should().BeEmpty();
    }
}
