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
        string accepted = """{ "accepted": [] }""", params string[] extraArgs)
    {
        var corpusPath = Path.Combine(_dir, "corpus.json");
        Corpus.Save(corpusPath, corpus.ToList());
        var report = Path.Combine(_dir, "report.md");
        var handler = new FakeServices(old, @new);
        var env = new Dictionary<string, string> { ["COMPAT_TENANT_KEY"] = TenantKey, ["COMPAT_BEARER"] = Bearer };
        var stdout = new StringWriter();
        var args = new List<string>
        {
            "--corpus", corpusPath, "--old-base", "https://old.test", "--new-base", "https://new.test",
            "--tenant-key-env", "COMPAT_TENANT_KEY", "--bearer-env", "COMPAT_BEARER", "--report", report,
            "--rules", Write("rules.json", """{ "default": {} }"""), "--accepted", Write("accepted.json", accepted),
        };
        args.AddRange(extraArgs);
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

    [Fact]
    public async Task Mutating_requests_are_skipped_unless_asked_for()
    {
        var corpus = new[] { Request(), Request(method: "POST", mutates: true) };

        var skipped = await Run(corpus, _ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.OK));
        skipped.Handler.Seen.Should().OnlyContain(r => r.Method == HttpMethod.Get).And.HaveCount(2);
        skipped.Report.Should().Contain("Skipped (mutating): 1");

        var sent = await Run(corpus, _ => Reply(HttpStatusCode.OK), _ => Reply(HttpStatusCode.OK), extraArgs: "--include-mutating");
        sent.Handler.Seen.Should().HaveCount(4);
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
            ["Cookie"] = "sess=" + CookieValue, ["Secret"] = SecretHeader, ["Authorization"] = "Bearer corpus-VALUE-111", ["x-blocks-key"] = "corpus-key-VALUE-222",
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
    [InlineData("Set-Cookie")]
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
