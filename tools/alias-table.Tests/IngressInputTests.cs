using AliasTable;
using FluentAssertions;

namespace AliasTable.Tests;

public class IngressInputTests
{
    // Realistic shape of `kubectl get ingress -o yaml`: nginx annotations, path rules that send other services' paths
    // to their services, regex-style paths from a rewrite rule.
    private const string DataIngress = """
        apiVersion: networking.k8s.io/v1
        kind: Ingress
        metadata:
          name: blocks-data
          annotations:
            nginx.ingress.kubernetes.io/proxy-body-size: 101m
            nginx.ingress.kubernetes.io/proxy-read-timeout: "600"
            nginx.ingress.kubernetes.io/proxy-send-timeout: "600s"
            nginx.ingress.kubernetes.io/proxy-buffering: "off"
        spec:
          ingressClassName: nginx
          rules:
            - host: dev-data.example.com
              http:
                paths:
                  - path: /api/Log
                    pathType: Prefix
                    backend: { service: { name: blocks-os, port: { number: 80 } } }
                  - path: /api/gateway
                    pathType: Prefix
                    backend: { service: { name: blocks-data, port: { number: 80 } } }
                  - path: /NotificationHub
                    pathType: Prefix
                    backend: { service: { name: blocks-logic, port: { number: 80 } } }
                  - path: /api(/|$)(.*)
                    pathType: ImplementationSpecific
                    backend: { service: { name: blocks-data, port: { number: 80 } } }
                  - path: /
                    pathType: Prefix
                    backend: { service: { name: blocks-data, port: { number: 80 } } }
        ---
        apiVersion: v1
        kind: Service
        metadata:
          name: ignored
        """;

    [Fact]
    public void A_kubernetes_ingress_gives_host_area_paths_and_settings()
    {
        var host = IngressReader.ReadText(DataIngress, "data.yaml").Should().ContainSingle().Subject;

        host.Host.Should().Be("dev-data.example.com");
        host.Area.Should().Be("data");
        host.Paths.Select(p => p.Path).Should().Equal("/api/Log", "/api/gateway", "/NotificationHub", "/api", "/");
        host.Settings!.ProxyBodySizeBytes.Should().Be(101L * 1024 * 1024);
        host.Settings.ReadTimeoutSeconds.Should().Be(600);
        host.Settings.SendTimeoutSeconds.Should().Be(600);
        host.Settings.ProxyBufferingOff.Should().BeTrue();
    }

    [Fact]
    public void An_ingress_with_two_hosts_gives_two_definitions()
    {
        const string yaml = """
            kind: Ingress
            metadata: { name: x }
            spec:
              rules:
                - host: stg-logic.example.com
                  http: { paths: [ { path: /api/notificationHub, pathType: Prefix } ] }
                - host: stg-mail.example.com
                  http: { paths: [ { path: /SesEvents/Receive, pathType: Exact } ] }
            """;

        var hosts = IngressReader.ReadText(yaml, "x.yaml");
        hosts.Select(h => (h.Host, h.Area)).Should().Equal(("stg-logic.example.com", "logic"), ("stg-mail.example.com", "logic"));
    }

    [Fact]
    public void The_area_annotation_wins_over_the_host_name()
    {
        const string yaml = """
            kind: Ingress
            metadata:
              name: x
              annotations: { alias-table/area: monitor }
            spec:
              rules:
                - host: health.example.com
                  http: { paths: [ { path: /ping, pathType: Exact } ] }
            """;

        IngressReader.ReadText(yaml, "x.yaml").Single().Area.Should().Be("monitor");
    }

    [Fact]
    public void A_host_whose_area_cannot_be_told_fails_and_names_the_host()
    {
        const string yaml = """
            kind: Ingress
            metadata: { name: x }
            spec:
              rules:
                - host: mystery.example.com
                  http: { paths: [ { path: /ping, pathType: Exact } ] }
            """;

        var act = () => IngressReader.ReadText(yaml, "x.yaml");
        act.Should().Throw<AliasTableException>().WithMessage("*mystery.example.com*alias-table/area*");
    }

    [Fact]
    public void The_simple_format_lists_host_area_and_paths()
    {
        const string yaml = """
            host: logic.example.com
            area: logic
            paths:
              - /api/Workflow/Webhook
              - path: /api/notificationHub
                webSocket: true
            settings:
              proxyBodySize: 51Mi
              readTimeoutSeconds: 3600
            """;

        var host = IngressReader.ReadText(yaml, "logic.yaml").Single();
        host.Paths.Should().Equal(new IngressPath("/api/Workflow/Webhook"), new IngressPath("/api/notificationHub", true));
        host.Settings!.ProxyBodySizeBytes.Should().Be(51L * 1024 * 1024);
        host.Settings.ReadTimeoutSeconds.Should().Be(3600);
    }

    [Theory]
    [InlineData("100m", 104857600L)]
    [InlineData("1g", 1073741824L)]
    [InlineData("512k", 524288L)]
    [InlineData("105906176", 105906176L)]
    [InlineData("0", long.MaxValue)]
    public void Nginx_sizes_are_read_as_bytes_and_zero_is_unlimited(string text, long expected)
    {
        IngressReader.ParseSize(text).Should().Be(expected);
    }

    [Fact]
    public void Settings_of_several_hosts_combine_to_the_largest_of_each()
    {
        var combined = IngressSettingsSummary.Largest(
        [
            new IngressSettings(ProxyBodySizeBytes: 15 * 1024 * 1024, ReadTimeoutSeconds: 60),
            new IngressSettings(ProxyBodySizeBytes: 101L * 1024 * 1024, SendTimeoutSeconds: 600, ProxyBufferingOff: true),
            null,
            new IngressSettings(ReadTimeoutSeconds: 3600, WebSocketServices: true),
        ]);

        combined.ProxyBodySizeBytes.Should().Be(101L * 1024 * 1024);
        combined.ReadTimeoutSeconds.Should().Be(3600);
        combined.SendTimeoutSeconds.Should().Be(600);
        combined.ProxyBufferingOff.Should().BeTrue();
        combined.WebSocketServices.Should().BeTrue();
    }

    [Fact]
    public void The_written_table_lists_every_rule_with_the_flags()
    {
        var yaml = AliasTableWriter.ToYaml(
            new IngressDefinition("data.example.com", "data", []),
            [new AliasRule("data.example.com", "/NotificationHub", "/api/logic/notificationHub", true), new AliasRule("data.example.com", "/ping", "/ping", false, true)]);

        yaml.Should().Contain("host: data.example.com").And.Contain("area: data");
        yaml.Should().Contain("pathPrefix: /NotificationHub").And.Contain("target: /api/logic/notificationHub");
        yaml.Should().Contain("webSocket: true").And.Contain("permanent: true");
    }
}
