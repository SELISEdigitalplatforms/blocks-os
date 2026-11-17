using AliasTable;
using FluentAssertions;

namespace AliasTable.Tests;

public sealed class CliTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "alias-table-" + Guid.NewGuid().ToString("N"));

    public CliTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Snapshot() => Path.Combine(SnapshotFixture.RepoRoot(), "server", "tests", "Api.Tests", "Parity", "snapshot");

    private string Write(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var code = Cli.Run(args, o, e);
        return (code, o.ToString(), e.ToString());
    }

    [Fact]
    public void Writes_one_table_per_host_and_the_largest_ingress_settings()
    {
        Write("in/data.yaml", """
            kind: Ingress
            metadata:
              name: d
              annotations: { nginx.ingress.kubernetes.io/proxy-body-size: 101m }
            spec:
              rules:
                - host: dev-data.example.com
                  http: { paths: [ { path: /api/Log, pathType: Prefix }, { path: /NotificationHub, pathType: Prefix } ] }
            """);
        Write("in/logic.yaml", """
            host: dev-logic.example.com
            area: logic
            paths: [ /api/notificationHub, /api/Workflow/Webhook ]
            settings: { readTimeoutSeconds: 3600 }
            """);
        Write("in/os.yaml", """
            host: dev-os.example.com
            area: os
            paths: [ /api/Project/Get ]
            """);

        var (code, output, err) = Run("--ingress", Path.Combine(_dir, "in"), "--snapshot", Snapshot(), "--out", Path.Combine(_dir, "out"));

        err.Should().BeEmpty();
        code.Should().Be(0);
        File.ReadAllText(Path.Combine(_dir, "out", "dev-data.example.com.alias-table.yaml")).Should().Contain("target: /api/os/Log");
        File.ReadAllText(Path.Combine(_dir, "out", "dev-logic.example.com.alias-table.yaml")).Should().Contain("webSocket: true");
        File.Exists(Path.Combine(_dir, "out", "dev-os.example.com.alias-table.yaml")).Should().BeFalse("the os host needs no aliases");
        var settings = File.ReadAllText(Path.Combine(_dir, "out", "os-host-ingress-settings.yaml"));
        settings.Should().Contain("proxyBodySizeBytes: 105906176").And.Contain("readTimeoutSeconds: 3600");
        settings.Should().NotMatchRegex(@"(?mi)sendTimeoutSeconds:[ \t]*$", "a limit nobody set is left out, not printed empty");
        output.Should().Contain("dev-data.example.com");
    }

    [Fact]
    public void A_path_without_an_owner_fails_with_exit_code_1_and_writes_nothing()
    {
        Write("in/data.yaml", """
            host: dev-data.example.com
            area: data
            paths: [ /api/Log/GetLogs, /api/Nope ]
            """);

        var (code, _, err) = Run("--ingress", Path.Combine(_dir, "in"), "--snapshot", Snapshot(), "--out", Path.Combine(_dir, "out"));

        code.Should().Be(1);
        err.Should().Contain("/api/Nope");
        Directory.Exists(Path.Combine(_dir, "out")).Should().BeFalse();
    }

    [Fact]
    public void Missing_arguments_print_usage()
    {
        var (code, _, err) = Run();
        code.Should().Be(2);
        err.Should().Contain("--ingress");
    }
}
