using System.Net;
using System.Text;
using CompatReplay;
using FluentAssertions;

namespace CompatReplay.Tests;

public sealed class ReplayTests : IDisposable
{
    private const string TenantKey = "tenant-key-VALUE-123";
    private const string Bearer = "bearer-VALUE-456";
    private const string CookieValue = "cookie-VALUE-789";
    private const string SecretHeader = "hmac-VALUE-000";
    private const string WriteKey = "write-key-VALUE-555";

    private readonly string _dir = Directory.CreateTempSubdirectory("compat-replay-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class FakeServices(Func<HttpRequestMessage, HttpResponseMessage> old, Func<HttpRequestMessage, HttpResponseMessage> @new) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Seen { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen.Add(request);
            return Task.FromResult(request.RequestUri!.Host == "old.test" ? old(request) : @new(request));
        }
    }

    private static HttpResponseMessage Reply(HttpStatusCode status, string body = "{}", params (string, string)[] headers)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        foreach (var (name, value) in headers)
        {
            response.Headers.TryAddWithoutValidation(name, value);
        }

        return response;
    }

    private static ReplayRequest Request(string method = "GET", string oldUrl = "/api/Things", string newUrl = "/api/os/Things", bool mutates = false, string area = "os", Dictionary<string, string>? headers = null) =>
        new(area, method, oldUrl, newUrl, headers ?? [], null, mutates);

    private string Write(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    private async Task<(int Exit, string Report, string Out, FakeServices Handler)> Run(
        IEnumerable<ReplayRequest> corpus, Func<HttpRequestMessage, HttpResponseMessage> old, Func<HttpRequestMessage, HttpResponseMessage> @new,
        string accepted = """{ "accepted": [] }""", string[]? oldBases = null, string[]? extraArgs = null)
    {
        var corpusPath = Path.Combine(_dir, "corpus.json");
        Corpus.Save(corpusPath, corpus.ToList());
        var report = Path.Combine(_dir, "report.md");
        var handler = new FakeServices(old, @new);
        var env = new Dictionary<string, string>
        {
            ["COMPAT_TENANT_KEY"] = TenantKey, ["COMPAT_BEARER"] = Bearer, ["COMPAT_WRITE_KEY"] = WriteKey,
            ["COMPAT_COOKIE"] = "sess=" + CookieValue, ["COMPAT_SECRET"] = SecretHeader,
            ["COMPAT_AUTH"] = "Bearer corpus-VALUE-111", ["COMPAT_KEY2"] = "corpus-key-VALUE-222",
        };
        var stdout = new StringWriter();
        var args = new List<string>
        {
            "--corpus", corpusPath, "--new-base", "https://new.test",
            "--tenant-key-env", "COMPAT_TENANT_KEY", "--bearer-env", "COMPAT_BEARER", "--report", report,
            "--rules", Write("rules.json", """{ "default": {} }"""), "--accepted", Write("accepted.json", accepted),
        };
        foreach (var oldBase in oldBases ?? ["https://old.test"])
        {
            args.AddRange(["--old-base", oldBase]);
        }

        args.AddRange(extraArgs ?? []);
        var exit = await Cli.RunAsync(args.ToArray(), name => env.GetValueOrDefault(name), stdout, stdout, handler);
        return (exit, File.Exists(report) ? File.ReadAllText(report) : string.Empty, stdout.ToString(), handler);
    }

    [Fact]
    public async Task Equal_answers_exit_0()
    {
        var run = await Run([Request()], _ => Reply(HttpStatusCode.OK, """{"a":1}"""), _ => Reply(HttpStatusCode.OK, """{"a":1}"""));

        run.Exit.Should().Be(0);
        run.Report.Should().Contain("Unexpected differences: 0");
    }

    [Fact]
    public async Task A_difference_not_in_the_accepted_list_exits_1_and_is_reported()
    {
        var run = await Run([Request()], _ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.InternalServerError));

        run.Exit.Should().Be(1);
        run.Report.Should().Contain("Unexpected differences: 1").And.Contain("GET /api/os/Things");
    }

    private const string AcceptedUnknownPath = """
        { "accepted": [ { "id": "unknown-api-path-404", "description": "SPA 200 becomes 404",
          "areas": ["os"], "oldStatus": "^200$", "newStatus": "^404$", "kinds": ["status", "header", "body"] } ] }
        """;

    [Fact]
    public async Task A_difference_in_the_accepted_list_is_reported_as_accepted_and_exits_0()
    {
        var run = await Run([Request(oldUrl: "/api/nope", newUrl: "/api/os/nope")],
            _ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.NotFound), AcceptedUnknownPath);

        run.Exit.Should().Be(0);
        run.Report.Should().Contain("Unexpected differences: 0").And.Contain("Accepted differences: 1").And.Contain("unknown-api-path-404");
    }

    [Fact]
    public async Task An_accepted_entry_does_not_cover_other_areas()
    {
        var run = await Run([Request(area: "data")], _ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.NotFound), AcceptedUnknownPath);

        run.Exit.Should().Be(1);
    }

    private static readonly string[] WriteArgs =
    [
        "--include-mutating", "--write-tenant-key-env", "COMPAT_WRITE_KEY", "--compat-tenant-id", "compat-tenant-1", "--allow-host", "old.test", "--allow-host", "new.test",
    ];

    [Fact]
    public async Task Mutating_requests_are_skipped_unless_asked_for()
    {
        var corpus = new[] { Request(), Request(method: "POST", mutates: true) };

        var skipped = await Run(corpus, _ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.OK));
        skipped.Handler.Seen.Should().OnlyContain(r => r.Method == HttpMethod.Get).And.HaveCount(2);
        skipped.Report.Should().Contain("Skipped (mutating): 1");

        var sent = await Run(corpus, _ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.OK), extraArgs: WriteArgs);
        sent.Handler.Seen.Should().HaveCount(4);
    }

    [Theory]
    [InlineData("--write-tenant-key-env", "--write-tenant-key-env")]
    [InlineData("--compat-tenant-id", "--compat-tenant-id")]
    [InlineData("--allow-host", "--allow-host")]
    public async Task Include_mutating_is_refused_without_each_guard_and_nothing_is_sent(string dropped, string named)
    {
        var args = new List<string>(WriteArgs);
        var at = args.IndexOf(dropped);
        var removeCount = dropped == "--allow-host" ? 4 : 2;
        args.RemoveRange(at, removeCount);

        var run = await Run([Request(method: "POST", mutates: true)], _ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.OK), extraArgs: args.ToArray());

        run.Exit.Should().Be(2);
        run.Out.Should().Contain(named);
        run.Handler.Seen.Should().BeEmpty();
    }

    [Fact]
    public async Task Include_mutating_is_refused_when_a_base_does_not_match_an_allowed_host()
    {
        var run = await Run([Request(method: "POST", mutates: true)], _ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.OK),
            extraArgs: ["--include-mutating", "--write-tenant-key-env", "COMPAT_WRITE_KEY", "--compat-tenant-id", "t1", "--allow-host", "*.stg.example.com"]);

        run.Exit.Should().Be(2);
        run.Out.Should().Contain("old.test");
        run.Handler.Seen.Should().BeEmpty();
    }

    [Theory]
    [InlineData("*.stg.*")]
    [InlineData("*")]
    [InlineData("*.test")]
    [InlineData("*.example.com")]
    [InlineData("*.*.example.com")]
    public async Task A_too_broad_allow_host_pattern_is_refused(string pattern)
    {
        var run = await Run([Request(method: "POST", mutates: true)], _ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.OK),
            extraArgs: ["--include-mutating", "--write-tenant-key-env", "COMPAT_WRITE_KEY", "--compat-tenant-id", "t1", "--allow-host", pattern]);

        run.Exit.Should().Be(2);
        run.Out.Should().Contain("--allow-host");
        run.Handler.Seen.Should().BeEmpty();
    }

    [Theory]
    [InlineData("*.stg.example.com", "data.stg.example.com", true)]
    [InlineData("*.stg.example.com", "DATA.STG.EXAMPLE.COM", true)]
    [InlineData("*.stg.example.com", "foo.stg.example.com.evil", false)]
    [InlineData("*.stg.example.com", "a.b.stg.example.com", false)]
    [InlineData("*.stg.example.com", "stg.example.com", false)]
    [InlineData("*.stg.example.com", "evilstg.example.com", false)]
    [InlineData("data.stg.example.com", "data.stg.example.com", true)]
    public void A_wildcard_matches_exactly_one_dns_label(string pattern, string host, bool matches)
    {
        Cli.HostMatches(pattern, host).Should().Be(matches);
    }

    [Fact]
    public async Task Include_mutating_is_refused_when_the_write_key_is_the_shared_key()
    {
        var run = await Run([Request(method: "POST", mutates: true)], _ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.OK),
            extraArgs: ["--include-mutating", "--write-tenant-key-env", "COMPAT_TENANT_KEY", "--compat-tenant-id", "t1", "--allow-host", "old.test", "--allow-host", "new.test"]);

        run.Exit.Should().Be(2);
        run.Handler.Seen.Should().BeEmpty();
    }

    [Fact]
    public async Task Reads_use_the_shared_key_and_writes_use_the_compat_key()
    {
        var run = await Run([Request(), Request(method: "POST", mutates: true)], _ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.OK), extraArgs: WriteArgs);

        run.Exit.Should().Be(0);
        run.Handler.Seen.Where(r => r.Method == HttpMethod.Get).Should().OnlyContain(r => r.Headers.GetValues("x-blocks-key").Single() == TenantKey);
        run.Handler.Seen.Where(r => r.Method == HttpMethod.Post).Should().OnlyContain(r => r.Headers.GetValues("x-blocks-key").Single() == WriteKey);
        run.Report.Should().Contain("compat-tenant-1").And.NotContain(WriteKey);
    }

    [Fact]
    public async Task Each_area_goes_to_its_own_old_base_and_the_area_filter_limits_the_run()
    {
        var corpus = new[] { Request(area: "os"), Request(area: "data", oldUrl: "/api/D", newUrl: "/api/data/D") };

        var run = await Run(corpus, _ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.OK), oldBases: ["os=https://old-os.test", "data=https://old-data.test"]);

        run.Handler.Seen.Select(r => r.RequestUri!.Host).Should().BeEquivalentTo("old-os.test", "old-data.test", "new.test", "new.test");

        var onlyData = await Run(corpus, _ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.OK), oldBases: ["os=https://old-os.test", "data=https://old-data.test"], extraArgs: ["--area", "data"]);
        onlyData.Handler.Seen.Select(r => r.RequestUri!.Host).Should().BeEquivalentTo("old-data.test", "new.test");
    }

    [Fact]
    public async Task A_row_whose_area_has_no_old_base_is_skipped_and_counted()
    {
        var run = await Run([Request(area: "data")], _ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.OK), oldBases: ["os=https://old-os.test"]);

        run.Handler.Seen.Should().BeEmpty();
        run.Report.Should().Contain("Skipped (no base): 1");
    }

    [Fact]
    public async Task Anonymous_rows_carry_no_bearer_and_host_tenant_rows_no_tenant_key()
    {
        var anonymous = Request() with { Tags = ["anonymous"] };
        var hostTenant = Request() with { Tags = ["no-tenant-key"] };

        var run = await Run([anonymous, hostTenant], _ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.OK));

        var seen = run.Handler.Seen;
        seen.Take(2).Should().OnlyContain(r => r.Headers.Authorization == null);
        seen.Skip(2).Should().OnlyContain(r => !r.Headers.Contains("x-blocks-key"));
        seen.Skip(2).Should().OnlyContain(r => r.Headers.Authorization != null);
    }

    [Fact]
    public async Task No_bearer_rows_carry_no_bearer_so_cookie_only_calls_stay_cookie_only()
    {
        var run = await Run([Request() with { Tags = ["no-bearer"] }], _ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.OK));

        run.Handler.Seen.Should().OnlyContain(r => r.Headers.Authorization == null);
    }

    [Fact]
    public async Task Gateway_rows_use_the_gateway_bases()
    {
        var gateway = Request() with { Tags = ["entry:gateway"] };

        var run = await Run([gateway], _ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.OK),
            oldBases: ["os=https://old-os.test", "gateway=https://old-gw.test"], extraArgs: ["--new-base", "gateway=https://new-gw.test"]);

        run.Handler.Seen.Select(r => r.RequestUri!.Host).Should().BeEquivalentTo("old-gw.test", "new-gw.test");
    }

    [Theory]
    [InlineData("https://evil.test/x")]
    [InlineData("//evil.test/x")]
    [InlineData("/\\evil.test/x")]
    [InlineData("api/relative")]
    [InlineData("http:/x")]
    [InlineData("/api/x://evil")]
    public void Loading_a_corpus_with_a_non_relative_url_fails(string url)
    {
        var path = Path.Combine(_dir, "urls.json");
        Corpus.Save(path, [Request(oldUrl: url)]);

        var act = () => Corpus.Load(path);

        act.Should().Throw<InvalidDataException>().Which.Message.Should().Contain("row 0");
    }

    [Fact]
    public void A_query_may_hold_a_url_but_the_path_may_not()
    {
        var path = Path.Combine(_dir, "urls2.json");
        Corpus.Save(path, [Request(oldUrl: "/api/x?redirect=https://ok.test/y", newUrl: "/api/os/x?next=//also/fine")]);

        Corpus.Load(path).Should().HaveCount(1);
    }

    [Fact]
    public async Task The_replayer_refuses_to_send_when_the_final_host_is_not_the_configured_base_host()
    {
        var handler = new FakeServices(_ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.OK));
        using var client = new HttpClient(handler);
        var options = new ReplayOptions(
            new Dictionary<string, Uri> { ["*"] = new("https://old.test/") }, new Dictionary<string, Uri> { ["*"] = new("https://new.test/") },
            null, null, null, null, false, null, null, NormaliseRules.None, AcceptedDifferences.None);

        var run = await Replayer.RunAsync([Request(oldUrl: "//evil.test/x"), Request(newUrl: "https://evil.test/x")], client, options);

        handler.Seen.Select(r => r.RequestUri!.Host).Should().NotContain("evil.test");
        run.Outcomes.Should().OnlyContain(o => o.Unexpected.Any(d => d.Kind == DifferenceKind.Transport));
        run.UnexpectedCount.Should().BeGreaterThan(0);
    }

    [Theory]
    [InlineData("*.stg.example.com", true)]
    [InlineData("data.stg.example.com", true)]
    [InlineData("old.test", true)]
    [InlineData("*.example.com", false)]
    [InlineData("*.com", false)]
    [InlineData("*", false)]
    [InlineData("*.stg.*", false)]
    [InlineData("*.*.stg.example.com", true)]
    public void An_allow_host_pattern_needs_three_literal_labels_after_the_last_star_or_no_star(string pattern, bool safe)
    {
        Cli.IsSafeHostPattern(pattern).Should().Be(safe);
    }

    [Theory]
    [InlineData("/api/x\ty")]
    [InlineData("/ api/x")]
    [InlineData("/api/x\u007f")]
    [InlineData("/\t/evil.test/x")]
    [InlineData("/api/x\n")]
    public void A_path_with_control_characters_or_whitespace_is_not_relative(string url)
    {
        Corpus.IsRelativePath(url).Should().BeFalse();
    }

    [Theory]
    [InlineData("/\t/evil.test/x")]
    [InlineData("/%2F%2Fevil.test")]
    [InlineData("/..//evil.test")]
    [InlineData("/\r\n/evil.test/x")]
    public async Task Tricky_paths_never_leave_the_base_host(string url)
    {
        var handler = new FakeServices(_ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.OK));
        using var client = new HttpClient(handler);
        var options = new ReplayOptions(
            new Dictionary<string, Uri> { ["*"] = new("https://old.test/") }, new Dictionary<string, Uri> { ["*"] = new("https://new.test/") },
            null, null, null, null, false, null, null, NormaliseRules.None, AcceptedDifferences.None);

        await Replayer.RunAsync([Request(oldUrl: url, newUrl: url)], client, options);

        handler.Seen.Select(r => r.RequestUri!.Host).Should().OnlyContain(h => h == "old.test" || h == "new.test");
    }

    [Fact]
    public async Task When_either_url_is_refused_neither_is_sent()
    {
        var handler = new FakeServices(_ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.OK));
        using var client = new HttpClient(handler);
        var options = new ReplayOptions(
            new Dictionary<string, Uri> { ["*"] = new("https://old.test/") }, new Dictionary<string, Uri> { ["*"] = new("https://new.test/") },
            null, null, null, null, false, null, null, NormaliseRules.None, AcceptedDifferences.None);

        var run = await Replayer.RunAsync([Request(oldUrl: "/api/Things", newUrl: "//evil.test/x"), Request(oldUrl: "https://evil.test/x", newUrl: "/api/os/Things")], client, options);

        handler.Seen.Should().BeEmpty();
        run.Outcomes.Should().OnlyContain(o => o.Unexpected.Any(d => d.Kind == DifferenceKind.Transport));
    }

    [Fact]
    public void A_host_tenant_row_that_mutates_is_refused_on_load()
    {
        var path = Path.Combine(_dir, "ht.json");
        Corpus.Save(path, [Request(method: "POST", mutates: true) with { Tags = ["no-tenant-key"] }]);

        var act = () => Corpus.Load(path);

        act.Should().Throw<InvalidDataException>().Which.Message.Should().Contain("no-tenant-key");
    }

    [Fact]
    public async Task The_replayer_never_sends_a_mutating_host_tenant_row()
    {
        var handler = new FakeServices(_ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.OK));
        using var client = new HttpClient(handler);
        var options = new ReplayOptions(
            new Dictionary<string, Uri> { ["*"] = new("https://old.test/") }, new Dictionary<string, Uri> { ["*"] = new("https://new.test/") },
            "shared", "write-key-x", null, null, true, "t1", null, NormaliseRules.None, AcceptedDifferences.None);

        var run = await Replayer.RunAsync([Request(method: "POST", mutates: true) with { Tags = ["no-tenant-key"] }], client, options);

        handler.Seen.Should().BeEmpty();
        run.UnexpectedCount.Should().BeGreaterThan(0);
    }

    [Fact]
    public void Loading_a_corpus_with_a_credential_header_value_fails_without_printing_it()
    {
        var path = Path.Combine(_dir, "creds.json");
        Corpus.Save(path, [Request(headers: new Dictionary<string, string> { ["Cookie"] = "sess=leaky-VALUE" })]);

        var act = () => Corpus.Load(path);

        act.Should().Throw<InvalidDataException>().Which.Message.Should().Contain("Cookie").And.NotContain("leaky-VALUE");
    }

    [Theory]
    [InlineData("Authorization")]
    [InlineData("x-blocks-key")]
    [InlineData("Secret")]
    public void Every_credential_header_name_is_refused_in_a_corpus_file(string name)
    {
        var path = Path.Combine(_dir, "creds2.json");
        Corpus.Save(path, [Request(headers: new Dictionary<string, string> { [name] = "v" })]);

        var act = () => Corpus.Load(path);

        act.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public async Task Credential_headers_may_be_environment_placeholders_resolved_at_run_time()
    {
        var headers = new Dictionary<string, string> { ["Cookie"] = "${COMPAT_COOKIE}" };

        var run = await Run([Request(headers: headers)], _ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.OK));

        run.Exit.Should().Be(0);
        run.Handler.Seen.Should().OnlyContain(r => r.Headers.GetValues("Cookie").Single() == "sess=" + CookieValue);
    }

    [Fact]
    public async Task A_placeholder_naming_an_unset_variable_is_a_usage_error_naming_only_the_variable()
    {
        var headers = new Dictionary<string, string> { ["Cookie"] = "${COMPAT_NOT_SET}" };

        var run = await Run([Request(headers: headers)], _ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.OK));

        run.Exit.Should().Be(2);
        run.Out.Should().Contain("COMPAT_NOT_SET");
        run.Handler.Seen.Should().BeEmpty();
    }

    [Fact]
    public async Task Requests_tagged_manual_are_never_sent()
    {
        var manual = Request() with { Tags = ["manual"] };

        var run = await Run([manual], _ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.OK));

        run.Handler.Seen.Should().BeEmpty();
        run.Report.Should().Contain("Skipped (manual): 1");
    }

    [Fact]
    public async Task Tenant_key_and_bearer_come_from_the_environment_and_are_sent_to_both_services()
    {
        var run = await Run([Request()], _ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.OK));

        run.Handler.Seen.Should().HaveCount(2).And.OnlyContain(r =>
            r.Headers.GetValues("x-blocks-key").Single() == TenantKey
            && r.Headers.Authorization!.ToString() == "Bearer " + Bearer);
    }

    [Fact]
    public async Task The_report_never_holds_a_credential_header_value_or_an_environment_secret()
    {
        var headers = new Dictionary<string, string>
        {
            ["Cookie"] = "${COMPAT_COOKIE}", ["Secret"] = "${COMPAT_SECRET}", ["Authorization"] = "${COMPAT_AUTH}", ["x-blocks-key"] = "${COMPAT_KEY2}",
        };
        var request = Request(oldUrl: "/api/Things?token=url-VALUE-333&page=2", newUrl: "/api/os/Things?token=url-VALUE-333&page=2", headers: headers);

        // The answers differ in a compared header whose value echoes the tenant key and the bearer token.
        var run = await Run([request],
            _ => Reply(HttpStatusCode.Found, "{}", ("Location", "/login?k=" + TenantKey)),
            _ => Reply(HttpStatusCode.Found, "{}", ("Location", "/login?b=" + Bearer)));

        run.Exit.Should().Be(1);
        run.Report.Should().Contain("Location").And.Contain("[redacted]");
        foreach (var secret in new[] { TenantKey, Bearer, CookieValue, SecretHeader, "corpus-VALUE-111", "corpus-key-VALUE-222", "url-VALUE-333" })
        {
            run.Report.Should().NotContain(secret);
            run.Out.Should().NotContain(secret);
        }
    }

    [Theory]
    [InlineData("Authorization")]
    [InlineData("authorization")]
    [InlineData("Cookie")]
    [InlineData("x-blocks-key")]
    [InlineData("Secret")]
    [InlineData("Proxy-Authorization")]
    public void Sensitive_header_names_never_show_a_value(string name)
    {
        var line = ReportWriter.FormatDifference(new Difference(DifferenceKind.Header, name, "old-VALUE", "new-VALUE"));

        line.Should().NotContain("VALUE").And.Contain("[redacted]");
    }

    [Fact]
    public void Query_values_of_token_like_parameters_are_redacted()
    {
        ReportWriter.RedactUrl("/api/x?token=abc&page=2&Signature=zzz&key=k")
            .Should().Be("/api/x?token=[redacted]&page=2&Signature=[redacted]&key=[redacted]");
    }

    [Fact]
    public async Task A_missing_environment_variable_is_a_usage_error_naming_the_variable_only()
    {
        var corpusPath = Path.Combine(_dir, "c.json");
        Corpus.Save(corpusPath, [Request()]);
        var stdout = new StringWriter();

        var exit = await Cli.RunAsync(
            ["--corpus", corpusPath, "--old-base", "https://old.test", "--new-base", "https://new.test", "--tenant-key-env", "NOPE_VAR", "--report", Path.Combine(_dir, "r.md")],
            _ => null, stdout, stdout);

        exit.Should().Be(2);
        stdout.ToString().Should().Contain("NOPE_VAR");
    }

    [Fact]
    public void Corpus_round_trips_bodies_headers_and_tags()
    {
        var path = Path.Combine(_dir, "rt.json");
        var original = new ReplayRequest("data", "POST", "/api/a", "/api/data/a", new Dictionary<string, string> { ["Content-Type"] = "application/json" },
            Encoding.UTF8.GetBytes("""{"x":1}"""), true, ["client:acme"]);

        Corpus.Save(path, [original]);
        var loaded = Corpus.Load(path).Single();

        loaded.Should().BeEquivalentTo(original);
    }
}
