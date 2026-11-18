using System.Text.Json;
using EndpointSnapshot;

// Usage: EndpointSnapshot <import-dir> <out-dir> [extras-dir]
//   <import-dir>  folder holding blocks-os, blocks-data, blocks-logic, blocks-localization, blocks-monitor (the repo's import/)
//   <out-dir>     receives os.json, data.json, logic.json, localization.json, monitor.json
//   [extras-dir]  hand-written <area>.json files for endpoints that are not on controllers (default: extras/ next to the tool)
// Each output file is the controller endpoints found by RouteExtractor plus the matching extras file.
if (args.Length < 2)
{
    Console.Error.WriteLine("usage: EndpointSnapshot <import-dir> <out-dir> [extras-dir]");
    return 2;
}

var importDir = Path.GetFullPath(args[0]);
var outDir = Path.GetFullPath(args[1]);
var extrasDir = args.Length > 2 ? Path.GetFullPath(args[2]) : Path.Combine(AppContext.BaseDirectory, "extras");
Directory.CreateDirectory(outDir);

var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };

// Area -> (repo, [(source folder relative to the repo, route prefix of that host)]).
// The mailbox sync host registers plain AddControllers(), without Genesis's api/ convention.
var areas = new (string Area, string Repo, (string Folder, string? Prefix)[] Hosts)[]
{
    ("os", "blocks-os", [("server/Api", "api")]),
    ("data", "blocks-data", [("server/Api", "api")]),
    ("logic", "blocks-logic", [("server/Api", "api"), ("server/MailBoxSyncService", null)]),
    ("localization", "blocks-localization", [("server/Api", "api")]),
    ("monitor", "blocks-monitor", [("server/Api", "api")]),
};

var failed = false;
foreach (var (area, repo, hosts) in areas)
{
    var repoDir = Path.Combine(importDir, repo);
    var endpoints = new List<SnapshotEndpoint>();

    foreach (var (folder, prefix) in hosts)
    {
        var hostDir = Path.Combine(repoDir, folder);
        var allFiles = Directory.EnumerateFiles(hostDir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Order(StringComparer.Ordinal)
            .ToList();
        var constants = RouteExtractor.CollectConstants(allFiles.Select(File.ReadAllText));
        var controllersDir = Path.Combine(hostDir, "Controllers") + Path.DirectorySeparatorChar;

        foreach (var file in allFiles.Where(f => f.StartsWith(controllersDir, StringComparison.Ordinal)))
        {
            var relative = Path.GetRelativePath(repoDir, file).Replace('\\', '/');
            endpoints.AddRange(RouteExtractor.Extract(File.ReadAllText(file), area, $"{repo}/{relative}", constants, prefix));
        }
    }

    var controllerCount = endpoints.Count;
    var extrasFile = Path.Combine(extrasDir, $"{area}.json");
    var extras = File.Exists(extrasFile)
        ? JsonSerializer.Deserialize<List<SnapshotEndpoint>>(File.ReadAllText(extrasFile), json)!
        : [];
    endpoints.AddRange(extras);

    var sorted = endpoints
        .OrderBy(e => e.Template, StringComparer.OrdinalIgnoreCase)
        .ThenBy(e => e.Method, StringComparer.Ordinal)
        .ThenBy(e => e.Source, StringComparer.Ordinal)
        .ToList();

    // The same method + route twice would be an AmbiguousMatchException at runtime in the old Api; surface it.
    foreach (var duplicate in sorted.GroupBy(e => (e.Method, Template: e.Template.ToLowerInvariant())).Where(g => g.Count() > 1))
    {
        Console.Error.WriteLine($"warning: {area}: {duplicate.Key.Method} {duplicate.Key.Template} appears {duplicate.Count()} times: {string.Join("; ", duplicate.Select(d => d.Source))}");
    }

    File.WriteAllText(Path.Combine(outDir, $"{area}.json"), JsonSerializer.Serialize(sorted, json) + "\n");
    Console.WriteLine($"{area}: {controllerCount} controller endpoints + {extras.Count} extras = {sorted.Count}");
}

return failed ? 1 : 0;
