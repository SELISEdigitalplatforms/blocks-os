using System.Diagnostics;
using System.Text;
using FluentAssertions;

namespace Drivers.Tests;

[CollectionDefinition(Name)]
public sealed class PackCollection : ICollectionFixture<PackFixture>
{
    public const string Name = "Pack";
}

/// <summary>
/// Packs the driver packages from a throwaway copy of the sources, so the test never touches the repository's own
/// <c>obj</c> and <c>bin</c> folders (and a pack never races a build or another pack on them). One fixture per test run;
/// the collection keeps the packs from overlapping, and the copy is deleted on dispose.
/// </summary>
public sealed class PackFixture : IDisposable
{
    // Everything the two packages build from, relative to server/.
    private static readonly string[] Sources =
    [
        "src/Drivers/Blocks.Driver",
        "src/Drivers/Storage.Driver",
        "src/DomainServices/Storage.DomainService",
        "src/DomainServices/Localization.DomainService",
        "src/Drivers/Eurolm.Driver",
        "src/Drivers/Observability.Driver",
        "src/DomainServices/Monitor.DomainService",
        "src/Shared/Blocks.Secrets",
    ];

    private static readonly string[] Files = ["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"];

    private readonly string _work = Path.Combine(Path.GetTempPath(), "blocks-pack-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, string> _packed = new();
    private bool _copied;

    /// <summary>Path of the <c>.nupkg</c> for <paramref name="package"/> (packed on first use).</summary>
    public string Pack(string package, string project)
    {
        lock (_packed)
        {
            if (_packed.TryGetValue(package, out var existing))
                return existing;

            EnsureCopy();
            var output = Path.Combine(_work, "out");
            Directory.CreateDirectory(output);
            Run(Path.Combine(_work, "server", project), output);
            var path = Directory.GetFiles(output, package + ".*.nupkg").Single(f => !f.EndsWith(".symbols.nupkg", StringComparison.Ordinal));
            _packed[package] = path;
            return path;
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_work))
                Directory.Delete(_work, recursive: true);
        }
        catch (IOException)
        {
            // A build server may still hold a file for a moment; the temp folder is cleaned by the OS later.
        }
    }

    private void EnsureCopy()
    {
        if (_copied)
            return;

        var root = ServerRoot();
        var target = Path.Combine(_work, "server");
        Directory.CreateDirectory(target);
        foreach (var file in Files)
            File.Copy(Path.Combine(root, file), Path.Combine(target, file));
        File.Copy(Path.Combine(Directory.GetParent(root)!.FullName, ".editorconfig"), Path.Combine(_work, ".editorconfig"), overwrite: true);
        foreach (var source in Sources)
            CopyTree(Path.Combine(root, source), Path.Combine(target, source));
        _copied = true;
    }

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from))
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (var directory in Directory.GetDirectories(from))
        {
            var name = Path.GetFileName(directory);
            if (name is "bin" or "obj")
                continue;
            CopyTree(directory, Path.Combine(to, name));
        }
    }

    private static void Run(string project, string output)
    {
        var csproj = project;
        // No build servers or reused MSBuild nodes: they would outlive the pack and keep the output pipes open.
        var start = new ProcessStartInfo("dotnet", $"pack \"{csproj}\" -c Release -o \"{output}\" --nologo -nodeReuse:false -p:UseSharedCompilation=false")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        start.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        using var process = Process.Start(start)!;
        var text = new StringBuilder();
        process.OutputDataReceived += (_, e) => { lock (text) text.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { lock (text) text.AppendLine(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        if (!process.WaitForExit(TimeSpan.FromMinutes(8)))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("dotnet pack did not finish for " + csproj);
        }

        process.WaitForExit(); // flush the async readers
        process.ExitCode.Should().Be(0, text.ToString());
    }

    private static string ServerRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Blocks.slnx")))
                return dir.FullName;
        }

        throw new InvalidOperationException("Blocks.slnx not found above " + AppContext.BaseDirectory);
    }
}
