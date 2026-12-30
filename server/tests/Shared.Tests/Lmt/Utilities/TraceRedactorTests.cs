using System.Collections.Generic;
using Blocks.Lmt.Utilities;
using FluentAssertions;

namespace Shared.Tests.Lmt.Utilities
{
    public class TraceRedactorTests
    {
        private const string Placeholder = "***REDACTED***";

        [Theory]
        [InlineData("http.request.header.Authorization")]
        [InlineData("SecurityContext")]
        [InlineData("api-key")]
        [InlineData("Api_Key")]
        [InlineData("Cookie")]
        [InlineData("access_token")]
        [InlineData("client-secret")]
        [InlineData("password")]
        [InlineData("db.passwd")]
        [InlineData("user.pwd")]
        [InlineData("credentials")]
        [InlineData("bearer")]
        public void RedactAttributes_SensitiveKey_MasksValueButKeepsKey(string key)
        {
            var attributes = new Dictionary<string, object?> { [key] = "something confidential" };

            TraceRedactor.RedactAttributes(attributes);

            attributes.Should().ContainKey(key);
            attributes[key].Should().Be(Placeholder);
        }

        [Fact]
        public void RedactAttributes_SensitiveKeyWithNonStringValue_IsAlsoMasked()
        {
            var attributes = new Dictionary<string, object?>
            {
                ["security.context"] = new Dictionary<string, object?> { ["UserId"] = "u1" }
            };

            TraceRedactor.RedactAttributes(attributes);

            attributes["security.context"].Should().Be(Placeholder);
        }

        [Theory]
        [InlineData("response.status.code", "200")]
        [InlineData("http.response.status_code", "500")]
        public void RedactAttributes_StatusCodeKeys_ArePreservedExactly(string key, string value)
        {
            var attributes = new Dictionary<string, object?> { [key] = value };

            TraceRedactor.RedactAttributes(attributes);

            attributes.Should().ContainKey(key);
            attributes[key].Should().Be(value);
        }

        [Fact]
        public void RedactAttributes_StatusCodeAsNumber_IsPreserved()
        {
            var attributes = new Dictionary<string, object?>
            {
                ["response.status.code"] = 200,
                ["http.response.status_code"] = 404
            };

            TraceRedactor.RedactAttributes(attributes);

            attributes["response.status.code"].Should().Be(200);
            attributes["http.response.status_code"].Should().Be(404);
        }

        [Fact]
        public void RedactAttributes_NonSensitiveStringWithEmbeddedJwt_MasksOnlyTheSecret()
        {
            var attributes = new Dictionary<string, object?>
            {
                ["http.request.headers"] =
                    "{ \"Accept\": \"application/json\", \"X-Forwarded\": \"" + "eyJ" + "hbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9." + "eyJ" + "zdWIiOiIxMjM0NTY3ODkwIn0." + "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk" + "\" }"
            };

            TraceRedactor.RedactAttributes(attributes);

            attributes["http.request.headers"].Should()
                .Be("{ \"Accept\": \"application/json\", \"X-Forwarded\": \"" + Placeholder + "\" }");
        }

        [Fact]
        public void RedactAttributes_GatewayHeaders_AreMaskedAndTheOthersKept()
        {
            var attributes = new Dictionary<string, object?>
            {
                ["http.headers"] =
                    "{\"Host\":\"app.test\",\"x-blocks-key\":\"tenant-1\",\"x-envoy-peer-metadata\":\"Q2x1c\\\"3Rlcg\"," +
                    "\"X-Envoy-External-Address\":\"10.0.0.5\",\"X-Original-For\":\"10.0.0.6:54352\",\"x-azure-fdid\":\"fd-1\"," +
                    "\"x-original-url\":\"/cb?state=1\\u0026code=hNO1j7\",\"x-request-id\":\"r-1\"}"
            };

            TraceRedactor.RedactAttributes(attributes);

            attributes["http.headers"].Should().Be(
                "{\"Host\":\"app.test\",\"x-blocks-key\":\"tenant-1\",\"x-envoy-peer-metadata\":\"" + Placeholder + "\"," +
                "\"X-Envoy-External-Address\":\"" + Placeholder + "\",\"X-Original-For\":\"" + Placeholder + "\",\"x-azure-fdid\":\"" + Placeholder + "\"," +
                "\"x-original-url\":\"/cb?state=1\\u0026code=" + Placeholder + "\",\"x-request-id\":\"r-1\"}");
        }

        [Theory]
        [InlineData("http.request.header.x-envoy-peer-metadata")]
        [InlineData("http.request.header.x_original_for")]
        [InlineData("http.request.header.x-azure-ref")]
        public void RedactAttributes_GatewayHeaderAsItsOwnAttribute_IsMasked(string key)
        {
            var attributes = new Dictionary<string, object?> { [key] = "internal" };

            TraceRedactor.RedactAttributes(attributes);

            attributes[key].Should().Be(Placeholder);
        }

        [Fact]
        public void RedactAttributes_SignInCodeInTheQueryAttribute_IsMasked()
        {
            var attributes = new Dictionary<string, object?>
            {
                ["http.query"] = "{\"code\":\"hNO1j7\",\"state\":\"st1\"}",
                ["error.body"] = "{\"code\":\"invalid_request\"}"
            };

            TraceRedactor.RedactAttributes(attributes);

            attributes["http.query"].Should().Be("{\"code\":\"" + Placeholder + "\",\"state\":\"st1\"}");
            attributes["error.body"].Should().Be("{\"code\":\"invalid_request\"}");
        }

        [Fact]
        public void RedactAttributes_NonSensitiveNumericAndBooleanValues_AreUnchanged()
        {
            var attributes = new Dictionary<string, object?>
            {
                ["http.request.duration"] = 12.5,
                ["retry.count"] = 3,
                ["cache.hit"] = true,
                ["nested"] = new Dictionary<string, object?> { ["depth"] = 2 }
            };
            var nested = attributes["nested"];

            TraceRedactor.RedactAttributes(attributes);

            attributes["http.request.duration"].Should().Be(12.5);
            attributes["retry.count"].Should().Be(3);
            attributes["cache.hit"].Should().Be(true);
            attributes["nested"].Should().BeSameAs(nested);
        }

        [Fact]
        public void RedactAttributes_EndpointNameValue_IsUnchanged()
        {
            var attributes = new Dictionary<string, object?>
            {
                ["http.route"] = "Api.Controllers.AuthenticationController.ImpersonationStatus (Api)"
            };

            TraceRedactor.RedactAttributes(attributes);

            attributes["http.route"].Should()
                .Be("Api.Controllers.AuthenticationController.ImpersonationStatus (Api)");
        }

        [Fact]
        public void RedactAttributes_NullValue_IsLeftAsNull()
        {
            var attributes = new Dictionary<string, object?> { ["some.key"] = null };

            TraceRedactor.RedactAttributes(attributes);

            attributes["some.key"].Should().BeNull();
        }

        [Fact]
        public void RedactBaggage_SensitiveKey_MasksValueButKeepsKey()
        {
            var baggage = new Dictionary<string, string>
            {
                ["SecurityContext"] = "{\"UserId\":\"u1\",\"Roles\":[\"admin\"]}",
                ["tenant.id"] = "acme"
            };

            TraceRedactor.RedactBaggage(baggage);

            baggage.Should().ContainKey("SecurityContext");
            baggage["SecurityContext"].Should().Be(Placeholder);
            baggage["tenant.id"].Should().Be("acme");
        }

        [Fact]
        public void RedactBaggage_NonSensitiveValueWithEmbeddedEmail_IsRedacted()
        {
            var baggage = new Dictionary<string, string> { ["caller"] = "jane.doe@example.com" };

            TraceRedactor.RedactBaggage(baggage);

            baggage["caller"].Should().Be(Placeholder);
        }

        [Fact]
        public void RedactAttributes_NullOrEmptyMap_DoesNotThrow()
        {
            var act = () =>
            {
                TraceRedactor.RedactAttributes(null);
                TraceRedactor.RedactAttributes(new Dictionary<string, object?>());
            };

            act.Should().NotThrow();
        }

        // The Genesis Redis client tags every cache span with the full key. The session checks every service runs on
        // each request put the IdP session id (the user's session cookie value) in it; IAM keys a refresh token by
        // the token itself. Test values are made up.
        [Theory]
        [InlineData("Key", "revoked_session:0a1b2c3d4e5f60718293a4b5c6d7e8f9", "revoked_session:" + Placeholder)]
        [InlineData("Key", "org_switched:c2Vzc2lvbi1pZC1mb3ItdGVzdHMtb25seQ==", "org_switched:" + Placeholder)]
        [InlineData("key", "revoked_session:0a1b2c3d4e5f60718293a4b5c6d7e8f9", "revoked_session:" + Placeholder)]
        [InlineData("Key", "iam:tenant-1:authcode:ab12", "iam:tenant-1:authcode:" + Placeholder)]
        [InlineData("Key", "0a1b2c3d4e5f60718293a4b5c6d7e8f9", Placeholder)]
        public void RedactAttributes_CacheKey_KeepsThePrefixAndMasksTheRest(string key, string value, string expected)
        {
            var attributes = new Dictionary<string, object?> { [key] = value };

            TraceRedactor.RedactAttributes(attributes);

            attributes[key].Should().Be(expected);
        }

        [Fact]
        public void RedactAttributes_CacheKey_EmptyOrNullStaysAsIs()
        {
            var attributes = new Dictionary<string, object?> { ["Key"] = string.Empty, ["key"] = null };

            TraceRedactor.RedactAttributes(attributes);

            attributes["Key"].Should().Be(string.Empty);
            attributes["key"].Should().BeNull();
        }

        [Fact]
        public void RedactAttributes_OtherKeysContainingKey_AreNotTreatedAsCacheKeys()
        {
            var attributes = new Dictionary<string, object?> { ["cache.key.prefix"] = "revoked_session:" };

            TraceRedactor.RedactAttributes(attributes);

            attributes["cache.key.prefix"].Should().Be("revoked_session:");
        }

        [Fact]
        public void RedactBaggage_NullOrEmptyMap_DoesNotThrow()
        {
            var act = () =>
            {
                TraceRedactor.RedactBaggage(null);
                TraceRedactor.RedactBaggage(new Dictionary<string, string>());
            };

            act.Should().NotThrow();
        }
    }
}
