using FluentAssertions;
using MongoDB.Bson;
using Workflow.DomainService.Nodes.ActionDataV1;

namespace Workflow.DomainService.Tests
{
    /// <summary>
    /// The Data Action node's REST helpers: the server copy of the playground's path guard (same accept or refusal
    /// name for every case of <c>client/app/modules/data/data-gateway/rest/path-guard.test.ts</c>), path filling and
    /// query building (C4, C12), method check (C11) and the mapping of gateway answers (C5, C6, C13).
    /// </summary>
    public class ActionDataV1RestTests
    {
        private static readonly Uri Gateway = new("https://api.example/data/v4/gateway");

        // ── Path guard: parity with checkGatewayPath ──────────────────────────────────────────────

        [Theory]
        [InlineData("RT/1", "not-relative")]
        [InlineData("http:x", "not-relative")]
        [InlineData("//evil.com/x", "double-slash")]
        [InlineData("/a//b", "double-slash")]
        [InlineData("/a\\b", "backslash")]
        [InlineData("/a/../b", "dot-segment")]
        [InlineData("/./a", "dot-segment")]
        [InlineData("/http:/x", "scheme")]
        [InlineData("/E:", "scheme")]
        [InlineData("/E:query:x", "scheme")]
        [InlineData("/:query", "scheme")]
        [InlineData("/E%3A", "scheme")]
        [InlineData("/E%3Aquery%3Ax", "scheme")]
        [InlineData("/E-1:query", "scheme")]
        [InlineData("/E:query1", "scheme")]
        [InlineData("/E%3A%2F%2Fevil.com", "scheme")]
        [InlineData("/E%3Aquery%2F..", "scheme")]
        [InlineData("/E:x@evil.com", "scheme")]
        [InlineData("/E:query%0A", "scheme")]
        [InlineData("/AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA:query", "scheme")] // 51 letters
        [InlineData("/a b", "control-or-space")]
        [InlineData("/a\u0000", "control-or-space")]
        [InlineData("/a\tb", "control-or-space")]
        [InlineData("/a\nb", "control-or-space")]
        [InlineData("/a\u007fb", "control-or-space")]
        [InlineData("/a\u00a0b", "control-or-space")]
        [InlineData("/a\ufeffb", "control-or-space")]
        [InlineData("/a?b=1", "query-or-fragment")]
        [InlineData("/a#b", "query-or-fragment")]
        [InlineData("/E/1#", "query-or-fragment")]
        [InlineData("/a #b", "control-or-space")]
        [InlineData("/a#//b", "query-or-fragment")]
        [InlineData("/E/%2e/1", "dot-segment")]
        [InlineData("/X/%2E%2e/E:deleteMany", "dot-segment")]
        [InlineData("/a/%2e%2e/%2e%2e/x", "dot-segment")]
        [InlineData("/E/.%2E", "dot-segment")]
        [InlineData("/E/%zz", "bad-escape")]
        [InlineData("/E/%", "bad-escape")]
        [InlineData("/E%3A%zz", "bad-escape")]
        [InlineData("/E/%E0%A4%A", "bad-escape")]
        [InlineData("/E/%C3%28", "bad-escape")] // escapes that are not UTF-8
        // Spec Example 6.
        [InlineData("/Orders/../Users", "dot-segment")]
        [InlineData("https://evil.example/x", "not-relative")]
        [InlineData("//evil.example/x", "double-slash")]
        [InlineData("/Orders/%2e%2e/Users", "dot-segment")]
        [InlineData("/Orders?pageNo=1", "query-or-fragment")]
        [InlineData("", "not-relative")]
        public void CheckPath_refuses_like_the_playground(string path, string refusal)
        {
            ActionDataV1Rest.CheckPath(path, Gateway).Should().Be(refusal);
        }

        [Theory]
        [InlineData("/RT_Blocklist")]
        [InlineData("/RT_Blocklist/abc-1")]
        [InlineData("/RT_Blocklist/a%20b")]
        [InlineData("/RT_Blocklist/a%2Eb")]
        [InlineData("/RT_Blocklist/%2e%2e%2e")]
        [InlineData("/RT_Blocklist/%25")]
        [InlineData("/")]
        [InlineData("/E/{itemId}")]
        [InlineData("/E:query")]
        [InlineData("/RT_Blocklist:insertMany")]
        [InlineData("/RT_Blocklist:updateMany")]
        [InlineData("/E%3AdeleteMany")]
        [InlineData("/E%3adeleteMany")]
        [InlineData("/AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA:query")] // 50 letters
        [InlineData("/E:DELETEMANY")]
        [InlineData("/E:DeleteMany/")]
        [InlineData("/E:unknown")]
        [InlineData("/http:x")]
        [InlineData("/E/%5Cx")]
        [InlineData("/a@evil.com")]
        [InlineData("/E/a:b")]
        [InlineData("/E/http:x")]
        [InlineData("/Orders/..%2FUsers%3Fx")]
        [InlineData("/Orders/caf%C3%A9")]
        [InlineData("/E\u0085x")] // NEL: white space in .NET, not in JavaScript's \s
        public void CheckPath_accepts_like_the_playground(string path)
        {
            ActionDataV1Rest.CheckPath(path, Gateway).Should().BeNull();
        }

        [Fact]
        public void CheckPath_uses_the_gateway_base_with_or_without_a_trailing_slash()
        {
            ActionDataV1Rest.CheckPath("/Orders", new Uri("https://api.example/data/v4/gateway/")).Should().BeNull();
        }

        // ── Path filling (C4) ─────────────────────────────────────────────────────────────────────

        private static Func<string, string?> Values(Dictionary<string, string?> values)
            => token => values.TryGetValue(token, out var value) ? value : token;

        [Theory]
        [InlineData("a b/c", "/Orders/a%20b%2Fc")]
        [InlineData("../Users?x", "/Orders/..%2FUsers%3Fx")]
        [InlineData("x&hardDelete=true#f", "/Orders/x%26hardDelete%3Dtrue%23f")]
        [InlineData("50%", "/Orders/50%25")]
        [InlineData("", "/Orders/")]
        [InlineData(null, "/Orders/")]
        public void FillPath_encodes_each_value_as_one_segment(string? value, string expected)
        {
            var path = ActionDataV1Rest.FillPath("/Orders/{{$json.id}}", Values(new() { ["{{$json.id}}"] = value }), out var colon);

            path.Should().Be(expected);
            colon.Should().BeFalse();
        }

        [Fact]
        public void FillPath_keeps_literal_text_as_typed()
        {
            ActionDataV1Rest.FillPath("/Orders%3AdeleteMany", _ => "unused", out _).Should().Be("/Orders%3AdeleteMany");
            ActionDataV1Rest.FillPath("/Orders/{itemId}", _ => "unused", out _).Should().Be("/Orders/{itemId}");
            ActionDataV1Rest.FillPath(null, _ => "unused", out _).Should().BeEmpty();
        }

        [Fact]
        public void FillPath_fills_several_tokens_with_their_own_values()
        {
            var path = ActionDataV1Rest.FillPath(
                "/{{$json.entity}}/{{ $node[\"A/B\"].json.id }}",
                Values(new() { ["{{$json.entity}}"] = "Orders", ["{{ $node[\"A/B\"].json.id }}"] = "o:1" }),
                out var colon);

            path.Should().Be("/Orders/o%3A1");
            colon.Should().BeFalse("a colon in a later segment is a record id, not a verb");
        }

        [Theory]
        [InlineData("/{{$json.v}}", "Orders:deleteMany")]
        [InlineData("/Orders{{$json.v}}", ":deleteMany")]
        [InlineData("/{{$json.v}}/x", "E:query")]
        public void FillPath_flags_a_value_that_puts_a_colon_in_the_first_segment(string template, string value)
        {
            var path = ActionDataV1Rest.FillPath(template, _ => value, out var colon);

            colon.Should().BeTrue();
            // The guard alone would accept it ("/E%3AdeleteMany" is a verb), hence the flag.
            path.Should().Contain("%3A");
        }

        [Fact]
        public void FillPath_value_that_is_a_dot_segment_is_refused_by_the_guard()
        {
            var path = ActionDataV1Rest.FillPath("/Orders/{{$json.id}}", _ => "..", out _);

            ActionDataV1Rest.CheckPath(path, Gateway).Should().Be("dot-segment");
        }

        // ── Query building (C4, C12) ──────────────────────────────────────────────────────────────

        [Fact]
        public void BuildQuery_encodes_names_and_values_in_stored_order_and_drops_empty_names()
        {
            var rows = new Dictionary<string, string>
            {
                ["pageNo"] = "1",
                ["{{$json.empty}}"] = "dropped",
                ["select"] = "{{$json.s}}",
                ["order"] = "Title:ASC",
                ["a b"] = "c,d",
            };

            var query = ActionDataV1Rest.BuildQuery(rows, Values(new()
            {
                ["{{$json.empty}}"] = "",
                ["{{$json.s}}"] = "Title&hardDelete=true",
            }));

            query.Should().Be("pageNo=1&select=Title%26hardDelete%3Dtrue&order=Title%3AASC&a%20b=c%2Cd");
        }

        [Fact]
        public void BuildQuery_without_rows_is_empty()
        {
            ActionDataV1Rest.BuildQuery(new Dictionary<string, string>(), _ => "x").Should().BeEmpty();
            ActionDataV1Rest.BuildQuery(null, _ => "x").Should().BeEmpty();
        }

        [Fact]
        public void BuildQuery_keeps_duplicate_names_after_resolution()
        {
            var rows = new Dictionary<string, string> { ["{{$json.a}}"] = "1", ["pageNo"] = "2" };

            ActionDataV1Rest.BuildQuery(rows, Values(new() { ["{{$json.a}}"] = "pageNo" }))
                .Should().Be("pageNo=1&pageNo=2");
        }

        [Fact]
        public void BuildQuery_missing_value_is_empty()
        {
            var rows = new Dictionary<string, string> { ["hardDelete"] = "{{$json.x}}" };

            ActionDataV1Rest.BuildQuery(rows, Values(new() { ["{{$json.x}}"] = null })).Should().Be("hardDelete=");
        }

        // ── Method (C11) and mode ─────────────────────────────────────────────────────────────────

        [Theory]
        [InlineData("GET", "GET")]
        [InlineData(" post ", "POST")]
        [InlineData("patch", "PATCH")]
        [InlineData("Put", "PUT")]
        [InlineData("delete", "DELETE")]
        [InlineData("HEAD", null)]
        [InlineData("OPTIONS", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void NormalizeMethod_accepts_only_the_five_gateway_methods(string? method, string? expected)
        {
            ActionDataV1Rest.NormalizeMethod(method).Should().Be(expected);
        }

        [Theory]
        [InlineData("rest", true)]
        [InlineData("REST", true)]
        [InlineData(" Rest ", true)]
        [InlineData("graphql", false)]
        [InlineData("guided", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void IsRestMode_only_for_rest(string? requestMode, bool expected)
        {
            ActionDataV1Rest.IsRestMode(requestMode).Should().Be(expected);
        }

        // ── Answers (C5, C6, C13) ─────────────────────────────────────────────────────────────────

        [Fact]
        public void GatewayError_copies_code_detail_and_errors_of_a_problem()
        {
            var output = ActionDataV1Rest.GatewayError(400, "Bad Request",
                """{"type":"t","title":"x","status":400,"code":"VALIDATION_ERROR","detail":"A 'where' is required.","errors":[{"field":"where"}],"traceId":"abc"}""");

            output["error"].AsBoolean.Should().BeTrue();
            output["status"].AsInt32.Should().Be(400);
            output["code"].AsString.Should().Be("VALIDATION_ERROR");
            output["detail"].AsString.Should().Be("A 'where' is required.");
            output["message"].AsString.Should().Be("Data gateway returned HTTP 400 VALIDATION_ERROR: A 'where' is required.");
            output["errors"].AsBsonArray[0]["field"].AsString.Should().Be("where");
            output.Names.Should().NotContain(["traceId", "title", "type"]);
        }

        [Fact]
        public void GatewayError_without_errors_has_no_errors_field()
        {
            var output = ActionDataV1Rest.GatewayError(404, "Not Found", """{"code":"NOT_FOUND","detail":"No record.","errors":null}""");

            output.Contains("errors").Should().BeFalse();
            output["message"].AsString.Should().Be("Data gateway returned HTTP 404 NOT_FOUND: No record.");
        }

        [Fact]
        public void GatewayError_problem_without_string_code_or_detail_uses_the_reason_phrase()
        {
            var output = ActionDataV1Rest.GatewayError(409, "Conflict", """{"code":7,"detail":{"x":1}}""");

            output["code"].AsString.Should().BeEmpty();
            output["detail"].AsString.Should().Be("Conflict");
            output["message"].AsString.Should().Be("Data gateway returned HTTP 409: Conflict");
        }

        [Theory]
        [InlineData(401, "Unauthorized", "")]
        [InlineData(502, "Bad Gateway", "<html><body>secret page</body></html>")]
        [InlineData(500, "Internal Server Error", "plain text with data")]
        [InlineData(400, "Bad Request", """[{"code":"X"}]""")]
        public void GatewayError_never_copies_a_body_that_is_not_a_JSON_object(int status, string reason, string body)
        {
            var output = ActionDataV1Rest.GatewayError(status, reason, body);

            output["status"].AsInt32.Should().Be(status);
            output["code"].AsString.Should().BeEmpty();
            output["detail"].AsString.Should().Be(reason);
            output["message"].AsString.Should().Be($"Data gateway returned HTTP {status}: {reason}");
            output.ToJson().Should().NotContain("secret page").And.NotContain("plain text");
        }

        [Fact]
        public void GatewayError_without_a_reason_phrase_uses_the_status()
        {
            ActionDataV1Rest.GatewayError(599, null, "")["detail"].AsString.Should().Be("599");
        }

        [Fact]
        public void ParseSuccessBody_keeps_a_JSON_object_as_it_is()
        {
            var output = ActionDataV1Rest.ParseSuccessBody(
                """{"items":[{"ItemId":"a"},{"ItemId":"b"}],"pageNo":1,"pageSize":2,"hasPreviousPage":false}""");

            output.Should().NotBeNull();
            output!["items"].AsBsonArray.Should().HaveCount(2);
            output["pageNo"].AsInt32.Should().Be(1);
            output["hasPreviousPage"].AsBoolean.Should().BeFalse();
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData(null)]
        public void ParseSuccessBody_blank_is_an_empty_object(string? body)
        {
            ActionDataV1Rest.ParseSuccessBody(body).Should().BeEquivalentTo(new BsonDocument());
        }

        [Theory]
        [InlineData("[1,2]")]
        [InlineData("\"text\"")]
        [InlineData("42")]
        [InlineData("<html></html>")]
        public void ParseSuccessBody_anything_but_an_object_is_unexpected(string body)
        {
            ActionDataV1Rest.ParseSuccessBody(body).Should().BeNull();
        }

        [Fact]
        public void Local_error_outputs_have_their_codes_and_messages()
        {
            var method = ActionDataV1Rest.UnsupportedMethod("HEAD");
            method["code"].AsString.Should().Be("UNSUPPORTED_METHOD");
            method["message"].AsString.Should().Be("The REST method 'HEAD' is not supported. Use GET, POST, PATCH, PUT or DELETE.");

            var refused = ActionDataV1Rest.PathRefused("dot-segment");
            refused["code"].AsString.Should().Be("PATH_REFUSED");
            refused["refusal"].AsString.Should().Be("dot-segment");
            refused["message"].AsString.Should().Be("The REST path was refused (dot-segment).");

            ActionDataV1Rest.InvalidJsonBody("Body is not valid JSON")["code"].AsString.Should().Be("INVALID_JSON_BODY");

            var unexpected = ActionDataV1Rest.UnexpectedResponse();
            unexpected["code"].AsString.Should().Be("UNEXPECTED_RESPONSE");
            unexpected["message"].AsString.Should().Be("The data gateway returned a response that is not a JSON object.");
        }
    }
}
