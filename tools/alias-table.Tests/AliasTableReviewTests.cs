using AliasTable;
using FluentAssertions;

namespace AliasTable.Tests;

public sealed class AliasTableReviewTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "alias-table-r-" + Guid.NewGuid().ToString("N"));

    public AliasTableReviewTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static IReadOnlyList<AliasRule> Run(IngressDefinition definition) => AliasTableGenerator.Generate(definition, SnapshotFixture.All);

    private static IngressDefinition Host(string area, params IngressPath[] paths) => new($"{area}.example.com", area, paths);

    private static AliasRule Single(IReadOnlyList<AliasRule> rules, string prefix)
        => rules.Should().ContainSingle(r => r.PathPrefix == prefix).Subject;

    // ---- I6: the owner comes from the backend service named in the ingress ----

    [Theory]
    [InlineData("blocks-os", "os")]
    [InlineData("dev-blocks-logic", "logic")]
    [InlineData("blocks-monitor-api", "monitor")]
    [InlineData("stg-blocks-localization", "localization")]
    [InlineData("blocks-data", "data")]
    [InlineData("blocks-logic-mailboxsync", "logic")]
    public void A_backend_service_name_maps_to_its_area(string service, string area)
    {
        IngressReader.AreaOfService(service).Should().Be(area);
    }

    [Fact]
    public void A_service_name_that_is_no_area_maps_to_nothing()
    {
        IngressReader.AreaOfService("mystery-service").Should().BeNull();
    }

    [Fact]
    public void The_backend_service_decides_the_owner_and_must_agree_with_the_snapshot()
    {
        Single(Run(Host("data", new IngressPath("/api/Log", BackendService: "blocks-os"))), "/api/Log").Target.Should().Be("/api/os/Log");

        var wrong = () => Run(Host("data", new IngressPath("/api/Log", BackendService: "blocks-data")));
        wrong.Should().Throw<AliasTableException>().WithMessage("*/api/Log*blocks-data*snapshot*");

        var wrongOther = () => Run(Host("data", new IngressPath("/api/gateway", BackendService: "blocks-os")));
        wrongOther.Should().Throw<AliasTableException>().WithMessage("*/api/gateway*");
    }

    [Fact]
    public void An_unmapped_backend_falls_back_to_the_snapshot_owner()
    {
        Single(Run(Host("data", new IngressPath("/api/Log", BackendService: "mystery"))), "/api/Log").Target.Should().Be("/api/os/Log");
    }

    [Fact]
    public void The_reader_takes_the_backend_service_of_each_path()
    {
        const string yaml = """
            kind: Ingress
            metadata: { name: x }
            spec:
              rules:
                - host: dev-data.example.com
                  http:
                    paths:
                      - { path: /api/Log, pathType: Prefix, backend: { service: { name: blocks-os, port: { number: 80 } } } }
            """;

        IngressReader.ReadText(yaml, "x.yaml").Single().Paths.Single().BackendService.Should().Be("blocks-os");
    }

    // ---- I7: a mailbox host with "/" expands to the MailBoxSyncService paths ----

    [Fact]
    public void A_mailbox_host_root_rule_expands_to_the_ses_route()
    {
        var rules = Run(new IngressDefinition("mail.example.com", "logic", [new IngressPath("/")], Mailbox: true));

        var ses = Single(rules, "/SesEvents/Receive");
        ses.Target.Should().Be("/logic/SesEvents/Receive");
        ses.Permanent.Should().BeTrue();
    }

    [Fact]
    public void A_mailbox_host_whose_root_expands_to_no_ses_rule_fails()
    {
        var snapshotWithoutMailbox = SnapshotFixture.All.Where(e => !e.Source.Contains("MailBoxSyncService", StringComparison.Ordinal)).ToList();

        var act = () => AliasTableGenerator.Generate(new IngressDefinition("mail.example.com", "logic", [new IngressPath("/")], Mailbox: true), snapshotWithoutMailbox);

        act.Should().Throw<AliasTableException>().WithMessage("*mail.example.com*SesEvents*");
    }

    [Fact]
    public void A_console_host_root_rule_is_still_skipped()
    {
        Run(Host("data", new IngressPath("/"))).Should().BeEmpty();
    }

    [Fact]
    public void The_reader_marks_a_mailbox_host_by_its_name_or_backend()
    {
        const string yaml = """
            kind: Ingress
            metadata: { name: x }
            spec:
              rules:
                - host: dev-mail.example.com
                  http: { paths: [ { path: /, pathType: Prefix } ] }
                - host: dev-sync.example.com
                  http: { paths: [ { path: /, pathType: Prefix, backend: { service: { name: blocks-logic-mailboxsync } } } ] }
            """;
        var annotated = yaml.Replace("metadata: { name: x }", "metadata:\n  name: x\n  annotations: { alias-table/area: logic }");

        var hosts = IngressReader.ReadText(annotated, "x.yaml");

        hosts.Should().OnlyContain(h => h.Mailbox);
    }

    // ---- I8: limits written into each alias file; floors ----

    [Fact]
    public void The_alias_file_of_a_host_carries_that_hosts_own_limits()
    {
        var host = new IngressDefinition("data.example.com", "data", [], new IngressSettings(ProxyBodySizeBytes: 101L * 1024 * 1024, ReadTimeoutSeconds: 600, ProxyBufferingOff: true));

        var yaml = AliasTableWriter.ToYaml(host, []);

        yaml.Should().Contain("ingressSettings:").And.Contain("proxyBodySizeBytes: 105906176").And.Contain("readTimeoutSeconds: 600").And.Contain("proxyBufferingOff: true");
    }

    [Fact]
    public void The_floor_adds_one_hour_timeouts_and_request_buffering_off()
    {
        var floored = IngressSettingsSummary.WithRequiredFloor(IngressSettingsSummary.Largest([null]));

        floored.ReadTimeoutSeconds.Should().Be(3600);
        floored.SendTimeoutSeconds.Should().Be(3600);
        floored.ProxyRequestBufferingOff.Should().BeTrue();
        floored.ProxyBodySizeBytes.Should().Be(105_906_176);
    }

    [Fact]
    public void A_larger_old_timeout_is_kept_above_the_floor()
    {
        var floored = IngressSettingsSummary.WithRequiredFloor(new IngressSettings(ReadTimeoutSeconds: 7200));

        floored.ReadTimeoutSeconds.Should().Be(7200);
    }

    [Fact]
    public void The_reader_reads_request_buffering_and_websocket_annotations()
    {
        const string yaml = """
            kind: Ingress
            metadata:
              name: x
              annotations:
                nginx.ingress.kubernetes.io/proxy-request-buffering: "off"
                alias-table/area: data
            spec:
              rules:
                - host: dev-data.example.com
                  http: { paths: [ { path: /api, pathType: Prefix } ] }
            """;

        IngressReader.ReadText(yaml, "x.yaml").Single().Settings!.ProxyRequestBufferingOff.Should().BeTrue();
    }

    // ---- I9: more permanent paths ----

    [Theory]
    [InlineData("localization", "/api/Language/Gets")]
    [InlineData("localization", "/api/Module/Gets")]
    [InlineData("monitor", "/api/Health/Ping")]
    public void These_paths_outside_systems_call_stay_permanent(string area, string path)
    {
        Single(Run(Host(area, new IngressPath(path))), path).Permanent.Should().BeTrue();
    }

    [Fact]
    public void Logic_health_ping_is_not_permanent_and_blanket_rules_list_the_new_permanent_paths()
    {
        Single(Run(Host("logic", new IngressPath("/api/Health/Ping"))), "/api/Health/Ping").Permanent.Should().BeFalse();
        Run(Host("localization", new IngressPath("/api"))).Should().Contain(r => r.PathPrefix == "/api/Module/Gets" && r.Permanent);
        Run(Host("monitor", new IngressPath("/api"))).Should().Contain(r => r.PathPrefix == "/api/Health/Ping" && r.Permanent);
    }

    // ---- M3: annotations that change the path ----

    [Fact]
    public void A_rewrite_target_or_use_regex_annotation_is_a_warning_on_the_definition()
    {
        const string yaml = """
            kind: Ingress
            metadata:
              name: x
              annotations:
                nginx.ingress.kubernetes.io/rewrite-target: /$2
                nginx.ingress.kubernetes.io/use-regex: "true"
            spec:
              rules:
                - host: dev-data.example.com
                  http: { paths: [ { path: /api, pathType: Prefix } ] }
            """;

        var host = IngressReader.ReadText(yaml, "x.yaml").Single();

        host.Warnings.Should().HaveCount(2);
        host.Warnings.Should().Contain(w => w.Contains("rewrite-target", StringComparison.Ordinal) && w.Contains("dev-data.example.com", StringComparison.Ordinal));
        AliasTableWriter.ToYaml(host, []).Should().Contain("warnings:").And.Contain("rewrite-target");
    }

    // ---- M5: the hub rule with a capital N ----

    [Fact]
    public void The_logic_host_gets_the_capital_N_hub_rule_with_web_socket_whether_or_not_it_listed_the_other_one()
    {
        var withLower = Run(Host("logic", new IngressPath("/api/notificationHub")));
        var blanket = Run(Host("logic", new IngressPath("/api")));

        foreach (var rules in new[] { withLower, blanket })
        {
            var hub = Single(rules, "/api/NotificationHub");
            hub.Target.Should().Be("/api/logic/NotificationHub");
            hub.WebSocket.Should().BeTrue();
        }

        Single(withLower, "/api/notificationHub").WebSocket.Should().BeTrue();
    }

    [Fact]
    public void Only_the_logic_console_host_gets_the_hub_rule()
    {
        Run(Host("data", new IngressPath("/api"))).Should().NotContain(r => r.PathPrefix == "/api/NotificationHub");
        Run(new IngressDefinition("mail.example.com", "logic", [new IngressPath("/SesEvents/Receive"), new IngressPath("/ping")], Mailbox: true)).Should().NotContain(r => r.PathPrefix == "/api/NotificationHub");
    }

    // ---- M4 through the CLI: os-host rules to other services ----

    [Fact]
    public void Os_host_rules_outside_api_that_go_to_other_services_are_listed_in_the_settings_file()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "in"));
        File.WriteAllText(Path.Combine(_dir, "in", "os.yaml"), """
            kind: Ingress
            metadata: { name: os }
            spec:
              rules:
                - host: dev-os.example.com
                  http:
                    paths:
                      - { path: /api/Log, pathType: Prefix, backend: { service: { name: blocks-os } } }
                      - { path: /api/Key, pathType: Prefix, backend: { service: { name: blocks-localization } } }
                      - { path: /NotificationHub, pathType: Prefix, backend: { service: { name: blocks-logic } } }
                      - { path: /app/data-gateway, pathType: Prefix, backend: { service: { name: blocks-data } } }
            """);
        var o = new StringWriter();

        var code = Cli.Run(["--ingress", Path.Combine(_dir, "in"), "--snapshot", Path.Combine(SnapshotFixture.RepoRoot(), "server", "tests", "Api.Tests", "Parity", "snapshot"), "--out", Path.Combine(_dir, "out")], o, new StringWriter());

        code.Should().Be(0);
        var settings = File.ReadAllText(Path.Combine(_dir, "out", "os-host-ingress-settings.yaml"));
        settings.Should().Contain("osHostRulesToOtherServices").And.Contain("/NotificationHub").And.Contain("/app/data-gateway").And.Contain("blocks-logic");
        settings.Should().NotContain("path: /api/Key", "paths under /api are routed by the Api itself");
        settings.Should().NotContain("path: /api/Log");
    }
}
