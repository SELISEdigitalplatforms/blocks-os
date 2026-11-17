namespace AliasTable;

public static class Cli
{
    private const string Usage =
        "usage: AliasTable --ingress <file-or-dir> --snapshot <snapshot-dir> --out <out-dir>\n"
        + "  --ingress   today's ingress definitions (Kubernetes Ingress YAML or the simple host/area/paths form)\n"
        + "  --snapshot  server/tests/Api.Tests/Parity/snapshot\n"
        + "  --out       receives <host>.alias-table.yaml per old host and os-host-ingress-settings.yaml";

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        string? ingress = null;
        string? snapshot = null;
        string? outDir = null;
        for (var i = 0; i + 1 < args.Length; i += 2)
        {
            switch (args[i])
            {
                case "--ingress": ingress = args[i + 1]; break;
                case "--snapshot": snapshot = args[i + 1]; break;
                case "--out": outDir = args[i + 1]; break;
                default: error.WriteLine($"unknown argument '{args[i]}'\n{Usage}"); return 2;
            }
        }

        if (ingress is null || snapshot is null || outDir is null)
        {
            error.WriteLine(Usage);
            return 2;
        }

        try
        {
            var hosts = Directory.Exists(ingress)
                ? IngressReader.ReadDirectory(ingress)
                : IngressReader.ReadText(File.ReadAllText(ingress), ingress);
            var all = SnapshotReader.ReadDirectory(snapshot);

            // Generate everything before writing anything, so a bad path leaves no half-finished output.
            var tables = hosts.Select(h => (Host: h, Rules: AliasTableGenerator.Generate(h, all))).ToList();

            foreach (var warning in hosts.SelectMany(h => h.Warnings ?? []))
            {
                output.WriteLine("warning: " + warning);
            }

            // Paths the os host sends to another service outside /api (inside /api the Api routes by itself).
            var osNotes = hosts.Where(h => h.Area == "os")
                .SelectMany(h => h.Paths.Where(p => p.BackendService is not null
                        && IngressReader.AreaOfService(p.BackendService) is { } backend && backend != "os"
                        && !p.Path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) && !p.Path.Equals("/api", StringComparison.OrdinalIgnoreCase))
                    .Select(p => new Dictionary<string, object> { ["host"] = h.Host, ["path"] = p.Path, ["backendService"] = p.BackendService!, ["area"] = IngressReader.AreaOfService(p.BackendService!)! }))
                .ToList();
            foreach (var note in osNotes)
            {
                output.WriteLine($"note: os host rule {note["path"]} goes to {note["backendService"]}; the merged os host serves it from the Api ({note["area"]}) or not at all: check");
            }

            Directory.CreateDirectory(outDir);
            foreach (var (host, rules) in tables.Where(t => t.Host.Area != "os"))
            {
                File.WriteAllText(Path.Combine(outDir, $"{host.Host}.alias-table.yaml"), AliasTableWriter.ToYaml(host, rules));
                output.WriteLine($"{host.Host} ({host.Area}): {rules.Count} rules, {rules.Count(r => r.Permanent)} permanent");
            }

            var found = IngressSettingsSummary.Largest(hosts.Select(h => h.Settings));
            File.WriteAllText(
                Path.Combine(outDir, "os-host-ingress-settings.yaml"),
                AliasTableWriter.SettingsToYaml(IngressSettingsSummary.WithRequiredFloor(found), hosts.Select(h => h.Host).Distinct().ToList(), found, osNotes));
            output.WriteLine("os-host-ingress-settings.yaml written");
            return 0;
        }
        catch (AliasTableException ex)
        {
            error.WriteLine(ex.Message);
            return 1;
        }
        catch (IOException ex)
        {
            error.WriteLine(ex.Message);
            return 1;
        }
    }
}
