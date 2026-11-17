using System.Net;
using System.Text;
using CompatReplay;
using FluentAssertions;

namespace CompatReplay.Tests;

public sealed class ComparerTests
{
    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK, params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        foreach (var (name, value) in headers)
        {
            if (!response.Headers.TryAddWithoutValidation(name, value))
            {
                response.Content.Headers.TryAddWithoutValidation(name, value);
            }
        }

        return response;
    }

    private static readonly NormaliseRules Rules = NormaliseRules.Parse("""
        { "default": { "ignoreKeys": ["id", "traceId"], "valuePatterns": [
            { "name": "iso-timestamp", "regex": "^\\d{4}-\\d{2}-\\d{2}T[\\d:.]+Z?$" } ] },
          "endpoints": [ { "method": "GET", "pathRegex": "^/api/os/Things$", "ignoreKeys": ["etag"] } ] }
        """);

    [Fact]
    public void Same_json_with_keys_in_another_order_is_equal()
    {
        var result = Comparer.Compare(Json("""{"a":1,"b":{"x":[1,2],"y":"z"}}"""), Json("""{"b":{"y":"z","x":[1,2]},"a":1}"""), Rules);

        result.Differences.Should().BeEmpty();
    }

    [Fact]
    public void Array_order_still_matters()
    {
        var result = Comparer.Compare(Json("""{"a":[1,2]}"""), Json("""{"a":[2,1]}"""), Rules);

        result.Differences.Should().NotBeEmpty().And.OnlyContain(d => d.Kind == DifferenceKind.Body);
    }

    [Fact]
    public void Differing_cache_control_is_a_header_difference()
    {
        var result = Comparer.Compare(
            Json("{}", HttpStatusCode.OK, ("Cache-Control", "no-store")),
            Json("{}", HttpStatusCode.OK, ("Cache-Control", "max-age=60")), Rules);

        result.Differences.Should().ContainSingle(d => d.Kind == DifferenceKind.Header && d.Name == "Cache-Control");
    }

    [Fact]
    public void Differing_status_is_a_status_difference()
    {
        var result = Comparer.Compare(Json("{}"), Json("{}", HttpStatusCode.NotFound), Rules);

        result.Differences.Should().ContainSingle(d => d.Kind == DifferenceKind.Status);
    }

    [Fact]
    public void A_differing_id_covered_by_rules_is_equal()
    {
        var result = Comparer.Compare(
            Json("""{"id":"a1","items":[{"id":"b1","name":"n"}],"traceId":"t1"}"""),
            Json("""{"id":"a2","items":[{"id":"b2","name":"n"}],"traceId":"t2"}"""), Rules);

        result.Differences.Should().BeEmpty();
    }

    [Fact]
    public void A_differing_value_not_covered_by_rules_names_the_path_not_the_values()
    {
        var result = Comparer.Compare(Json("""{"items":[{"name":"secret-old"}]}"""), Json("""{"items":[{"name":"secret-new"}]}"""), Rules);

        var difference = result.Differences.Should().ContainSingle().Subject;
        difference.Kind.Should().Be(DifferenceKind.Body);
        difference.Name.Should().Be("$.items[0].name");
        (difference.OldValue + difference.NewValue).Should().BeNullOrEmpty("body values may hold tokens and never reach a report");
    }

    [Fact]
    public void Timestamps_matching_a_value_pattern_are_equal()
    {
        var result = Comparer.Compare(Json("""{"at":"2026-01-01T10:00:00Z"}"""), Json("""{"at":"2026-11-17T11:22:33.123Z"}"""), Rules);

        result.Differences.Should().BeEmpty();
    }

    [Fact]
    public void Endpoint_rules_apply_by_method_and_path()
    {
        var oldResponse = Json("""{"etag":"1"}""");
        var newResponse = Json("""{"etag":"2"}""");
        oldResponse.RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://old.test/api/Things");
        newResponse.RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://new.test/api/os/Things");

        Comparer.Compare(oldResponse, newResponse, Rules).Differences.Should().BeEmpty();
        Comparer.Compare(Json("""{"etag":"1"}"""), Json("""{"etag":"2"}"""), Rules).Differences.Should().HaveCount(1);
    }

    private static HttpResponseMessage At(HttpResponseMessage response, string url)
    {
        response.RequestMessage = new HttpRequestMessage(HttpMethod.Get, url);
        return response;
    }

    [Fact]
    public void An_absolute_location_to_the_service_itself_compares_by_path_and_query()
    {
        var result = Comparer.Compare(
            At(Json("{}", HttpStatusCode.Created, ("Location", "https://old.test/api/gateway/x?a=1")), "https://old.test/api/x"),
            At(Json("{}", HttpStatusCode.Created, ("Location", "https://new.test/api/gateway/x?a=1")), "https://new.test/api/os/x"), Rules);

        result.Differences.Should().BeEmpty();
    }

    [Fact]
    public void An_absolute_location_to_another_host_is_a_difference()
    {
        var result = Comparer.Compare(
            At(Json("{}", HttpStatusCode.Found, ("Location", "https://old.test/login")), "https://old.test/api/x"),
            At(Json("{}", HttpStatusCode.Found, ("Location", "https://elsewhere.test/login")), "https://new.test/api/os/x"), Rules);

        result.Differences.Should().ContainSingle(d => d.Kind == DifferenceKind.Header && d.Name == "Location");
    }

    [Fact]
    public void Header_names_outside_the_compared_set_are_ignored()
    {
        var result = Comparer.Compare(
            Json("{}", HttpStatusCode.OK, ("Date", "a"), ("X-Trace", "s=1"), ("Server", "x")),
            Json("{}", HttpStatusCode.OK, ("Date", "b"), ("Server", "y")), Rules);

        result.Differences.Should().BeEmpty();
    }

    [Fact]
    public void Non_json_bodies_compare_exactly()
    {
        static HttpResponseMessage Html(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/html") };

        Comparer.Compare(Html("<p>a</p>"), Html("<p>a</p>"), Rules).Differences.Should().BeEmpty();
        Comparer.Compare(Html("<p>a</p>"), Html("<p>b</p>"), Rules).Differences.Should().ContainSingle(d => d.Kind == DifferenceKind.Body && d.Name == "body");
    }

    // ---- ignored keys keep their presence and JSON kind

    [Fact]
    public void An_ignored_key_missing_on_one_side_is_still_a_difference()
    {
        Comparer.Compare(Json("""{"id":"a","n":1}"""), Json("""{"n":1}"""), Rules).Differences.Should().ContainSingle(d => d.Name == "$.id");
    }

    [Fact]
    public void An_ignored_key_with_another_json_kind_is_still_a_difference()
    {
        Comparer.Compare(Json("""{"id":"a"}"""), Json("""{"id":5}"""), Rules).Differences.Should().ContainSingle(d => d.Name == "$.id");
        Comparer.Compare(Json("""{"id":"a"}"""), Json("""{"id":null}"""), Rules).Differences.Should().ContainSingle(d => d.Name == "$.id");
        Comparer.Compare(Json("""{"id":"a"}"""), Json("""{"id":"b"}"""), Rules).Differences.Should().BeEmpty();
    }

    [Fact]
    public void Value_patterns_apply_only_to_their_keys_when_scoped()
    {
        var scoped = NormaliseRules.Parse("""
            { "default": { "valuePatterns": [ { "name": "ts", "regex": "^\\d{4}-\\d{2}-\\d{2}T[\\d:]+Z$", "keys": ["createdAt"] } ] } }
            """);

        Comparer.Compare(Json("""{"createdAt":"2026-01-01T00:00:00Z"}"""), Json("""{"createdAt":"2026-02-02T00:00:00Z"}"""), scoped).Differences.Should().BeEmpty();
        Comparer.Compare(Json("""{"name":"2026-01-01T00:00:00Z"}"""), Json("""{"name":"2026-02-02T00:00:00Z"}"""), scoped).Differences.Should().ContainSingle();
    }

    [Fact]
    public void The_shipped_rules_do_not_hide_item_ids_or_unscoped_guids_and_timestamps()
    {
        var shipped = NormaliseRules.Load(Path.Combine(CorpusBuilderTests.RepoRoot(), "tools", "CompatReplay", "rules.json"));

        Comparer.Compare(Json("""{"itemId":"1"}"""), Json("""{"itemId":"2"}"""), shipped).Differences.Should().ContainSingle();
        Comparer.Compare(Json("""{"name":"00000000-0000-0000-0000-000000000001"}"""), Json("""{"name":"00000000-0000-0000-0000-000000000002"}"""), shipped).Differences.Should().ContainSingle();
        Comparer.Compare(Json("""{"label":"2026-01-01T00:00:00Z"}"""), Json("""{"label":"2026-02-02T00:00:00Z"}"""), shipped).Differences.Should().ContainSingle();
        Comparer.Compare(Json("""{"createdDate":"2026-01-01T00:00:00Z"}"""), Json("""{"createdDate":"2026-02-02T00:00:00Z"}"""), shipped).Differences.Should().BeEmpty();
    }

    [Fact]
    public void Swagger_rule_is_anchored_so_other_paths_containing_swagger_keep_their_bodies()
    {
        var shipped = NormaliseRules.Load(Path.Combine(CorpusBuilderTests.RepoRoot(), "tools", "CompatReplay", "rules.json"));
        var a = At(Json("""{"x":1}"""), "https://old.test/api/os/Docs/swagger-notes");
        var b = At(Json("""{"x":2}"""), "https://new.test/api/os/Docs/swagger-notes");
        var c = At(Json("""{"x":1}"""), "https://old.test/swagger/v1/swagger.json");
        var d = At(Json("""{"x":2}"""), "https://new.test/swagger/v1/swagger.json");

        Comparer.Compare(a, b, shipped).Differences.Should().ContainSingle();
        Comparer.Compare(c, d, shipped).Differences.Should().BeEmpty();
    }

    // ---- numbers and nulls

    [Theory]
    [InlineData("""{"a":1}""", """{"a":1.0}""")]
    [InlineData("""{"a":1}""", """{"a":"1"}""")]
    [InlineData("""{"a":true}""", """{"a":"true"}""")]
    [InlineData("""{"a":null}""", """{}""")]
    [InlineData("""{}""", """{"a":null}""")]
    [InlineData("""{"a":null}""", """{"a":0}""")]
    [InlineData("""{"a":1e2}""", """{"a":100}""")]
    public void Numbers_compare_by_raw_text_and_kinds_and_null_is_not_missing(string left, string right)
    {
        Comparer.Compare(Json(left), Json(right), Rules).Differences.Should().ContainSingle(d => d.Kind == DifferenceKind.Body);
    }

    [Fact]
    public void Identical_numbers_are_equal()
    {
        Comparer.Compare(Json("""{"a":1.50,"b":-2,"c":null}"""), Json("""{"c":null,"b":-2,"a":1.50}"""), Rules).Differences.Should().BeEmpty();
    }

    // ---- more headers

    [Theory]
    [InlineData("Content-Disposition", "attachment; filename=a.csv", "attachment; filename=b.csv")]
    [InlineData("Vary", "Origin", "Accept-Encoding")]
    [InlineData("Allow", "GET, POST", "GET")]
    [InlineData("WWW-Authenticate", "Bearer", "Basic")]
    [InlineData("Retry-After", "5", "10")]
    [InlineData("Access-Control-Expose-Headers", "ETag", "Location")]
    [InlineData("Access-Control-Max-Age", "600", "60")]
    public void The_added_headers_are_compared(string name, string oldValue, string newValue)
    {
        var result = Comparer.Compare(Json("{}", HttpStatusCode.OK, (name, oldValue)), Json("{}", HttpStatusCode.OK, (name, newValue)), Rules);

        result.Differences.Should().ContainSingle(d => d.Kind == DifferenceKind.Header && d.Name == name);
    }

    [Fact]
    public void Vary_and_allow_compare_as_sets()
    {
        Comparer.Compare(Json("{}", HttpStatusCode.OK, ("Vary", "Origin, Accept-Encoding"), ("Allow", "GET, POST")),
            Json("{}", HttpStatusCode.OK, ("Vary", "accept-encoding,origin"), ("Allow", "POST,GET")), Rules).Differences.Should().BeEmpty();
    }

    [Fact]
    public void Set_cookie_compares_name_and_attributes_with_the_value_redacted()
    {
        var withSecure = Json("{}", HttpStatusCode.OK, ("Set-Cookie", "sess=AAA-secret; Path=/; HttpOnly; Secure; SameSite=Lax; Expires=Wed, 01 Jan 2026 00:00:00 GMT"));
        var withoutSecure = Json("{}", HttpStatusCode.OK, ("Set-Cookie", "sess=BBB-secret; Path=/; HttpOnly; SameSite=Lax; Expires=Thu, 02 Jan 2026 00:00:00 GMT"));

        var difference = Comparer.Compare(withSecure, withoutSecure, Rules).Differences.Should().ContainSingle().Subject;

        difference.Name.Should().Be("Set-Cookie");
        (difference.OldValue + difference.NewValue).Should().Contain("sess=[redacted]").And.NotContain("secret").And.Contain("secure");
    }

    [Fact]
    public void Set_cookie_with_the_same_attributes_and_other_values_or_expiry_is_equal()
    {
        Comparer.Compare(
            Json("{}", HttpStatusCode.OK, ("Set-Cookie", "sess=AAA; Path=/; HttpOnly; Max-Age=60")),
            Json("{}", HttpStatusCode.OK, ("Set-Cookie", "sess=BBB; httponly; path=/; Max-Age=3600")), Rules).Differences.Should().BeEmpty();
        Comparer.Compare(Json("{}", HttpStatusCode.OK, ("Set-Cookie", "sess=A")), Json("{}"), Rules).Differences.Should().ContainSingle(d => d.Name == "Set-Cookie");
    }

    // ---- decode failures

    [Fact]
    public void A_body_that_does_not_decode_is_reported_not_compared_raw()
    {
        static HttpResponseMessage Broken()
        {
            var content = new ByteArrayContent([1, 2, 3, 4]);
            content.Headers.ContentEncoding.Add("gzip");
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }

        var result = Comparer.Compare(Broken(), Broken(), Rules);

        result.Differences.Should().Contain(d => d.Kind == DifferenceKind.Body && d.Name == "decode:old")
            .And.Contain(d => d.Kind == DifferenceKind.Body && d.Name == "decode:new");
    }

    // ---- report formatting

    [Theory]
    [InlineData("Location")]
    [InlineData("Link")]
    public void Location_and_link_values_go_through_url_redaction(string name)
    {
        var line = ReportWriter.FormatDifference(new Difference(DifferenceKind.Header, name, "/cb?token=OLD-SECRET&x=1", "<https://h/p?code=NEW-SECRET>; rel=\"next\""));

        line.Should().NotContain("OLD-SECRET").And.NotContain("NEW-SECRET").And.Contain("[redacted]").And.Contain("x=1");
    }

    [Theory]
    [InlineData("")]
    [InlineData(";")]
    [InlineData(" ; ;")]
    public void An_empty_or_semicolon_only_set_cookie_does_not_throw(string value)
    {
        var act = () => Comparer.Compare(Json("{}", HttpStatusCode.OK, ("Set-Cookie", value)), Json("{}"), Rules);

        act.Should().NotThrow();
    }
}
