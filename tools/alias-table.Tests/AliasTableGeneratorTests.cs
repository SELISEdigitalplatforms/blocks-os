using AliasTable;
using FluentAssertions;

namespace AliasTable.Tests;

public class AliasTableGeneratorTests
{
    private static IReadOnlyList<AliasRule> Run(string host, string area, params string[] paths)
        => AliasTableGenerator.Generate(
            new IngressDefinition(host, area, paths.Select(p => new IngressPath(p)).ToList()),
            SnapshotFixture.All);

    private static AliasRule Single(IReadOnlyList<AliasRule> rules, string prefix)
        => rules.Should().ContainSingle(r => r.PathPrefix == prefix).Subject;

    [Fact]
    public void Data_host_log_path_goes_to_the_os_area()
    {
        var rule = Single(Run("data.example.com", "data", "/api/Log/GetLogs"), "/api/Log/GetLogs");
        rule.Host.Should().Be("data.example.com");
        rule.Target.Should().Be("/api/os/Log/GetLogs");
        rule.WebSocket.Should().BeFalse();
    }

    [Fact]
    public void Data_host_gateway_path_stays_in_the_data_area()
    {
        Single(Run("data.example.com", "data", "/api/gateway"), "/api/gateway").Target.Should().Be("/api/data/gateway");
    }

    [Fact]
    public void Logic_host_notification_hub_is_a_web_socket_in_the_logic_area()
    {
        var rule = Single(Run("logic.example.com", "logic", "/api/notificationHub"), "/api/notificationHub");
        rule.Target.Should().Be("/api/logic/notificationHub");
        rule.WebSocket.Should().BeTrue();
    }

    [Fact]
    public void Data_host_hub_outside_api_goes_to_the_logic_hub()
    {
        var rule = Single(Run("data.example.com", "data", "/NotificationHub"), "/NotificationHub");
        rule.Target.Should().Be("/api/logic/notificationHub");
        rule.WebSocket.Should().BeTrue();
    }

    [Fact]
    public void Mailbox_host_ses_path_goes_to_the_logic_ses_route()
    {
        var rule = Single(Run("mail.example.com", "logic", "/SesEvents/Receive"), "/SesEvents/Receive");
        rule.Target.Should().Be("/logic/SesEvents/Receive");
        rule.Permanent.Should().BeTrue();
    }

    [Theory]
    [InlineData("data")]
    [InlineData("logic")]
    [InlineData("localization")]
    [InlineData("monitor")]
    public void Ping_on_every_host_goes_to_the_new_ping(string area)
    {
        var rule = Single(Run($"{area}.example.com", area, "/ping"), "/ping");
        rule.Target.Should().Be("/ping");
        rule.Permanent.Should().BeTrue();
    }

    [Fact]
    public void Monitor_database_diagnostics_move_under_the_monitor_area()
    {
        Single(Run("monitor.example.com", "monitor", "/health/databases"), "/health/databases")
            .Target.Should().Be("/api/monitor/health/databases");
    }

    /// <summary>
    /// logic's CSP report endpoint is served at the root, <c>POST /csp-report</c> (Task 20,
    /// <c>Api/Composition/Logic/CspReportEndpoint.cs</c>), not under the logic area.
    /// </summary>
    [Fact]
    public void Logic_csp_report_stays_at_the_root()
    {
        var rule = Single(Run("logic.example.com", "logic", "/csp-report"), "/csp-report");
        rule.Target.Should().Be("/csp-report");
        AliasTableGenerator.TargetIsServed(rule.Target, SnapshotFixture.All).Should().BeTrue();
    }

    [Fact]
    public void A_path_the_host_serves_itself_wins_over_the_same_path_in_os()
    {
        // api/Mail/Gets exists in both os and logic: the logic host's own service served it.
        Single(Run("logic.example.com", "logic", "/api/Mail/Gets"), "/api/Mail/Gets").Target.Should().Be("/api/logic/Mail/Gets");
    }

    [Fact]
    public void A_path_only_one_other_area_serves_goes_there()
    {
        // localization's Key controller called through the logic host
        Single(Run("logic.example.com", "logic", "/api/Key/Gets"), "/api/Key/Gets").Target.Should().Be("/api/localization/Key/Gets");
    }

    [Fact]
    public void A_prefix_rule_covers_templates_with_parameters()
    {
        var rule = Single(Run("logic.example.com", "logic", "/api/Workflow/Webhook"), "/api/Workflow/Webhook");
        rule.Target.Should().Be("/api/logic/Workflow/Webhook");
    }

    [Fact]
    public void Path_matching_ignores_case_and_a_trailing_slash()
    {
        var rule = Single(Run("data.example.com", "data", "/API/log/getlogs/"), "/API/log/getlogs");
        rule.Target.Should().Be("/api/os/log/getlogs");
    }

    [Fact]
    public void A_path_with_no_snapshot_owner_fails_generation()
    {
        var act = () => Run("data.example.com", "data", "/api/DoesNotExist/Anything");
        act.Should().Throw<AliasTableException>().WithMessage("*/api/DoesNotExist/Anything*");
    }

    [Fact]
    public void A_path_outside_api_with_no_known_target_fails_generation()
    {
        var act = () => Run("data.example.com", "data", "/app/data-gateway");
        act.Should().Throw<AliasTableException>().WithMessage("*/app/data-gateway*");
    }

    [Fact]
    public void Logic_webhook_rule_is_permanent_and_a_console_path_is_not()
    {
        var rules = Run("logic.example.com", "logic", "/api/Workflow/Webhook", "/api/Workflow/Get");
        Single(rules, "/api/Workflow/Webhook").Permanent.Should().BeTrue();
        Single(rules, "/api/Workflow/Get").Permanent.Should().BeFalse();
    }

    [Fact]
    public void Data_zip_download_and_localization_uilm_files_are_permanent()
    {
        Single(Run("data.example.com", "data", "/api/objects/download-zip"), "/api/objects/download-zip").Permanent.Should().BeTrue();
        Single(Run("loc.example.com", "localization", "/api/Key/GetUilmFile"), "/api/Key/GetUilmFile").Permanent.Should().BeTrue();
    }

    [Fact]
    public void A_blanket_api_rule_maps_to_the_own_area_and_lists_the_permanent_paths_it_covers()
    {
        var rules = Run("logic.example.com", "logic", "/api");
        var blanket = Single(rules, "/api");
        blanket.Target.Should().Be("/api/logic");
        blanket.Permanent.Should().BeFalse();
        rules.Should().Contain(r => r.PathPrefix == "/api/Workflow/Webhook" && r.Permanent && r.Target == "/api/logic/Workflow/Webhook");
    }

    [Fact]
    public void The_root_rule_is_the_console_and_gets_no_alias()
    {
        Run("data.example.com", "data", "/").Should().BeEmpty();
    }

    [Fact]
    public void The_os_host_needs_no_aliases()
    {
        Run("os.example.com", "os", "/api/Project/Get").Should().BeEmpty();
    }

    [Fact]
    public void An_explicit_web_socket_flag_is_kept()
    {
        var rules = AliasTableGenerator.Generate(
            new IngressDefinition("data.example.com", "data", [new IngressPath("/api/Log/Live", WebSocket: true)]),
            SnapshotFixture.All);
        rules.Should().ContainSingle().Which.WebSocket.Should().BeTrue();
    }

    [Fact]
    public void Every_rule_of_a_generated_table_targets_a_snapshot_endpoint_or_a_known_shared_route()
    {
        var rules = Run("data.example.com", "data", "/api/Log/GetLogs", "/api/gateway", "/ping", "/NotificationHub", "/api/Notification/Save");
        foreach (var rule in rules)
        {
            AliasTableGenerator.TargetIsServed(rule.Target, SnapshotFixture.All).Should().BeTrue($"{rule.PathPrefix} -> {rule.Target}");
        }
    }
}
