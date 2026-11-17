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
            response.Headers.TryAddWithoutValidation(name, value);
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

    [Fact]
    public void Absolute_location_headers_compare_by_path_and_query()
    {
        var result = Comparer.Compare(
            Json("{}", HttpStatusCode.Created, ("Location", "https://old.test/api/gateway/x?a=1")),
            Json("{}", HttpStatusCode.Created, ("Location", "https://new.test/api/gateway/x?a=1")), Rules);

        result.Differences.Should().BeEmpty();
    }

    [Fact]
    public void Header_names_outside_the_compared_set_are_ignored()
    {
        var result = Comparer.Compare(
            Json("{}", HttpStatusCode.OK, ("Date", "a"), ("Set-Cookie", "s=1"), ("Server", "x")),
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
}
