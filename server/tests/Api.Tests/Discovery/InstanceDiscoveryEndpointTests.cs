using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Api.Composition.Discovery;
using Blocks.Hosting.Web;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit.Abstractions;

namespace Api.Tests.Discovery;

/// <summary>
/// <c>/.well-known/blocks.json</c> (spec #394) on a small host: the endpoint behind the os host's forwarded headers,
/// console security headers and SPA fallback, with in-memory configuration, a temp web root and, after
/// <c>UseRouting</c>, a stand-in for Genesis's middleware that refuses everything (a short-circuit endpoint never
/// reaches it). All values are made up.
/// </summary>
public sealed class InstanceDiscoveryEndpointTests(ITestOutputHelper output)
{
    private const string TenantId = "0f0e0d0c0b0a09080706050403020100";

    /// <summary>Every key set (example 1), with made-up values.</summary>
    private static Dictionary<string, string?> FullConfiguration() => new(StringComparer.Ordinal)
    {
        ["FrontendRuntime:BLOCKS_INSTANCE_NAME"] = "Acme Blocks",
        ["FrontendRuntime:BLOCKS_BASE_DOMAIN"] = "acme.test",
        ["FrontendRuntime:BLOCKS_PLATFORM_VERSION"] = "2026.12.0",
        ["FrontendRuntime:BLOCKS_PUBLIC_API_BASE_URL"] = "https://api.acme.test",
        ["FrontendRuntime:BLOCKS_IAM_BASE_URL"] = "https://iam.acme.test",
        ["FrontendRuntime:BLOCKS_OS_BASE_URL"] = "https://os.acme.test",
        ["FrontendRuntime:BLOCKS_X_BLOCKS_KEY"] = TenantId,
        ["FrontendRuntime:BLOCKS_CLI_CLIENT_ID"] = "cli-client-id",
        ["FrontendRuntime:BLOCKS_OS_CLIENT_ID"] = "console-client-id",
        ["FrontendRuntime:BLOCKS_LOCALIZATION_CLIENT_ID"] = "localization-client-id",
    };

    private static readonly string[] _documentKeys =
    [
        "schemaVersion", "name", "serviceVersion", "platformVersion", "apiBaseUrl", "apiRouting", "iamBaseUrl",
        "osBaseUrl", "rootTenantId", "oidcDiscoveryUrl", "clients",
    ];

    // ---- H1, C2: the document and nothing else ----

    [Fact]
    public async Task H1_C2_returns_exactly_the_allowlisted_document_and_no_other_configuration()
    {
        var configuration = FullConfiguration();
        // Values that must never leave the host (C2).
        configuration["FrontendRuntime:BLOCKS_API_BASE_URL"] = "https://internal-os.acme.test";
        configuration["FrontendRuntime:BLOCKS_ROLLBAR_CLIENT_TOKEN"] = "rollbar-token-not-public";
        configuration["FrontendRuntime:BLOCKS_IAM_CLIENT_SECRET"] = "iam-client-secret-not-public";
        configuration["ConnectionStrings:Mongo"] = "mongo-connection-not-public";
        configuration["ChatGptEncryptedSecret"] = "chatgpt-secret-not-public";
        await using var host = await DiscoveryHost.StartAsync(configuration);

        using var response = await host.Client.GetAsync(InstanceDiscoveryEndpoint.Path);
        var text = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.ToString().Should().Be("application/json; charset=utf-8");
        text.Should().Be(
            "{\"schemaVersion\":1,\"name\":\"Acme Blocks\",\"serviceVersion\":\"v4\",\"platformVersion\":\"2026.12.0\","
            + "\"apiBaseUrl\":\"https://api.acme.test\",\"apiRouting\":\"gateway\",\"iamBaseUrl\":\"https://iam.acme.test\","
            + "\"osBaseUrl\":\"https://os.acme.test\",\"rootTenantId\":\"" + TenantId + "\","
            + "\"oidcDiscoveryUrl\":\"https://iam.acme.test/" + TenantId + "/.well-known/openid-configuration\","
            + "\"clients\":{\"cli\":\"cli-client-id\",\"console\":\"console-client-id\",\"localization\":\"localization-client-id\"}}");
        using var document = JsonDocument.Parse(text);
        document.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal(_documentKeys);
        document.RootElement.GetProperty("clients").EnumerateObject().Select(p => p.Name).Should().Equal("cli", "console", "localization");
        text.Should().NotContainAny("internal-os", "not-public");
    }

    // ---- H2, H3, H4: sources and lookup order ----

    [Fact]
    public async Task H3_environment_variable_wins_over_the_configuration_value()
    {
        var environment = new Dictionary<string, string?>
        {
            ["FrontendRuntime__BLOCKS_X_BLOCKS_KEY"] = "from-environment",
            ["FrontendRuntime__BLOCKS_PUBLIC_API_BASE_URL"] = "https://api-from-environment.acme.test/",
            ["FrontendRuntime__BLOCKS_CLI_CLIENT_ID"] = "",
        };
        await using var host = await DiscoveryHost.StartAsync(FullConfiguration(), environment);

        var json = await host.GetJsonAsync();

        json.GetProperty("rootTenantId").GetString().Should().Be("from-environment");
        json.GetProperty("apiBaseUrl").GetString().Should().Be("https://api-from-environment.acme.test");
        // An empty variable does not shadow the configured value (as RuntimeConfigRewriter reads it).
        json.GetProperty("clients").GetProperty("cli").GetString().Should().Be("cli-client-id");
    }

    [Fact]
    public void H2_root_tenant_comes_from_the_console_key_and_falls_back_to_RootTenantId()
    {
        Read(FullConfiguration()).RootTenantId.Should().Be(TenantId);

        var configuration = FullConfiguration();
        configuration.Remove("FrontendRuntime:BLOCKS_X_BLOCKS_KEY");
        configuration["RootTenantId"] = "root-tenant-fallback";
        Read(configuration).RootTenantId.Should().Be("root-tenant-fallback");
    }

    [Fact]
    public async Task H4_example_3_api_base_url_never_falls_back_to_BLOCKS_API_BASE_URL()
    {
        var configuration = FullConfiguration();
        configuration["FrontendRuntime:BLOCKS_PUBLIC_API_BASE_URL"] = "__BLOCKS_PUBLIC_API_BASE_URL__";
        configuration["FrontendRuntime:BLOCKS_API_BASE_URL"] = "https://os.acme.test";
        await using var host = await DiscoveryHost.StartAsync(configuration);

        using var response = await host.Client.GetAsync(InstanceDiscoveryEndpoint.Path);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await response.Content.ReadAsStringAsync()).Should().Be("{\"error\":\"discovery_not_configured\",\"missing\":[\"apiBaseUrl\"]}");
    }

    [Fact]
    public void Iam_falls_back_to_the_idp_key_and_console_client_to_the_oidc_key()
    {
        var configuration = FullConfiguration();
        configuration.Remove("FrontendRuntime:BLOCKS_IAM_BASE_URL");
        configuration["FrontendRuntime:BLOCKS_IDP_BASE_URL"] = "https://idp.acme.test/";
        configuration.Remove("FrontendRuntime:BLOCKS_OS_CLIENT_ID");
        configuration["FrontendRuntime:BLOCKS_OIDC_CLIENT_ID"] = "oidc-client-id";

        var settings = Read(configuration);

        settings.IamBaseUrl.Should().Be("https://idp.acme.test");
        settings.ConsoleClientId.Should().Be("oidc-client-id");
    }

    // ---- H5, C10: URLs ----

    [Fact]
    public async Task H5_C10_trailing_slashes_are_removed_and_the_oidc_url_has_no_double_slash()
    {
        var configuration = FullConfiguration();
        configuration["FrontendRuntime:BLOCKS_PUBLIC_API_BASE_URL"] = " https://api.acme.test/ ";
        configuration["FrontendRuntime:BLOCKS_IAM_BASE_URL"] = "https://iam.acme.test//";
        configuration["FrontendRuntime:BLOCKS_OS_BASE_URL"] = "https://os.acme.test/";
        await using var host = await DiscoveryHost.StartAsync(configuration);

        var json = await host.GetJsonAsync();

        json.GetProperty("apiBaseUrl").GetString().Should().Be("https://api.acme.test");
        json.GetProperty("iamBaseUrl").GetString().Should().Be("https://iam.acme.test");
        json.GetProperty("osBaseUrl").GetString().Should().Be("https://os.acme.test");
        json.GetProperty("oidcDiscoveryUrl").GetString().Should().Be($"https://iam.acme.test/{TenantId}/.well-known/openid-configuration");
        foreach (var field in new[] { "apiBaseUrl", "iamBaseUrl", "osBaseUrl", "oidcDiscoveryUrl" })
        {
            var value = json.GetProperty(field).GetString()!;
            value.Should().NotEndWith("/");
            value["https://".Length..].Should().NotContain("//");
        }
    }

    [Theory]
    [InlineData("https://api.acme.test", "https://api.acme.test")]
    [InlineData("https://api.acme.test/v4/", "https://api.acme.test/v4")]
    [InlineData("http://localhost:5000/", "http://localhost:5000")]
    [InlineData("http://api.acme.test", null)]
    [InlineData("ftp://api.acme.test", null)]
    [InlineData("api.acme.test", null)]
    [InlineData("/api", null)]
    [InlineData("https://api.acme.test/?a=1", null)]
    [InlineData("https://api.acme.test/#top", null)]
    [InlineData("https://api.acme.test//v4", null)]
    [InlineData("https://__BLOCKS_PUBLIC_API_BASE_URL__", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void C10_url_rules(string? value, string? expected)
    {
        InstanceDiscoverySettings.Url(value).Should().Be(expected);
    }

    [Fact]
    public void C2_a_url_with_user_info_counts_as_unset()
    {
        // Built, not written out, so no credential-like literal sits in the source.
        var withUserInfo = new UriBuilder("https", "api.acme.test") { UserName = "name", Password = "value" }.Uri.ToString();

        InstanceDiscoverySettings.Url(withUserInfo).Should().BeNull();
    }

    // ---- H6, H7, H8, example 2 ----

    [Fact]
    public async Task H6_H7_example_2_unset_cli_client_and_platform_version_are_null_with_200()
    {
        var configuration = FullConfiguration();
        configuration.Remove("FrontendRuntime:BLOCKS_CLI_CLIENT_ID");
        configuration["FrontendRuntime:BLOCKS_PLATFORM_VERSION"] = "__BLOCKS_PLATFORM_VERSION__";
        configuration.Remove("FrontendRuntime:BLOCKS_LOCALIZATION_CLIENT_ID");
        await using var host = await DiscoveryHost.StartAsync(configuration);

        using var response = await host.Client.GetAsync(InstanceDiscoveryEndpoint.Path);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        document.RootElement.GetProperty("clients").GetProperty("cli").ValueKind.Should().Be(JsonValueKind.Null);
        document.RootElement.GetProperty("clients").GetProperty("localization").ValueKind.Should().Be(JsonValueKind.Null);
        document.RootElement.GetProperty("platformVersion").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public void H7_platform_version_is_trimmed()
    {
        var configuration = FullConfiguration();
        configuration["FrontendRuntime:BLOCKS_PLATFORM_VERSION"] = "  2026.12.1 \n";
        Read(configuration).PlatformVersion.Should().Be("2026.12.1");
    }

    [Fact]
    public async Task H8_name_falls_back_to_the_base_domain_then_to_the_request_host()
    {
        var configuration = FullConfiguration();
        configuration.Remove("FrontendRuntime:BLOCKS_INSTANCE_NAME");
        await using (var host = await DiscoveryHost.StartAsync(configuration))
        {
            (await host.GetJsonAsync()).GetProperty("name").GetString().Should().Be("acme.test");
        }

        configuration["FrontendRuntime:BLOCKS_BASE_DOMAIN"] = " ";
        await using (var host = await DiscoveryHost.StartAsync(configuration, baseAddress: "https://os.acme.test:8443"))
        {
            (await host.GetJsonAsync()).GetProperty("name").GetString().Should().Be("os.acme.test");
        }
    }

    // ---- H9, example 7: osBaseUrl from the request ----

    [Theory]
    [InlineData("https://os.acme.test", "https://os.acme.test")]
    [InlineData("https://OS.Acme.test:8443", "https://os.acme.test:8443")]
    [InlineData("http://localhost:5000", "http://localhost:5000")]
    [InlineData("http://os.acme.test", null)]
    public async Task H9_example_7_os_base_url_falls_back_to_an_https_or_localhost_request_origin(string baseAddress, string? expected)
    {
        var configuration = FullConfiguration();
        configuration.Remove("FrontendRuntime:BLOCKS_OS_BASE_URL");
        await using var host = await DiscoveryHost.StartAsync(configuration, baseAddress: baseAddress);

        using var response = await host.Client.GetAsync(InstanceDiscoveryEndpoint.Path);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        document.RootElement.GetProperty("osBaseUrl").GetString().Should().Be(expected);
    }

    [Fact]
    public async Task H9_forwarded_proto_counts_only_from_a_trusted_proxy()
    {
        var configuration = FullConfiguration();
        configuration.Remove("FrontendRuntime:BLOCKS_OS_BASE_URL");
        configuration["ForwardedHeaders:KnownProxies:0"] = "10.0.0.1";

        await using (var trusted = await DiscoveryHost.StartAsync(configuration, baseAddress: "http://os.acme.test", remoteIp: "10.0.0.1"))
        {
            (await trusted.GetJsonAsync(("X-Forwarded-Proto", "https"))).GetProperty("osBaseUrl").GetString()
                .Should().Be("https://os.acme.test");
        }

        await using (var untrusted = await DiscoveryHost.StartAsync(configuration, baseAddress: "http://os.acme.test", remoteIp: "203.0.113.7"))
        {
            (await untrusted.GetJsonAsync(("X-Forwarded-Proto", "https"))).GetProperty("osBaseUrl").ValueKind
                .Should().Be(JsonValueKind.Null);
        }

        // Without configured proxies nothing is trusted.
        configuration.Remove("ForwardedHeaders:KnownProxies:0");
        await using (var none = await DiscoveryHost.StartAsync(configuration, baseAddress: "http://os.acme.test", remoteIp: "10.0.0.1"))
        {
            (await none.GetJsonAsync(("X-Forwarded-Proto", "https"), ("X-Forwarded-Host", "attacker.test")))
                .GetProperty("osBaseUrl").ValueKind.Should().Be(JsonValueKind.Null);
        }
    }

    [Fact]
    public async Task H9_forwarded_host_never_changes_the_origin()
    {
        var configuration = FullConfiguration();
        configuration.Remove("FrontendRuntime:BLOCKS_OS_BASE_URL");
        configuration["ForwardedHeaders:KnownProxies:0"] = "10.0.0.1";
        await using var host = await DiscoveryHost.StartAsync(configuration, baseAddress: "http://os.acme.test", remoteIp: "10.0.0.1");

        var json = await host.GetJsonAsync(("X-Forwarded-Proto", "https"), ("X-Forwarded-Host", "attacker.test"));

        json.GetProperty("osBaseUrl").GetString().Should().Be("https://os.acme.test");
    }

    [Theory]
    [InlineData("os.acme.test/evil")]
    [InlineData("user@attacker.test")]
    [InlineData("os.acme.test?x=1")]
    public void H9_a_malformed_host_gives_no_origin(string host)
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Request.Host = new HostString(host);

        InstanceDiscoverySettings.RequestOrigin(context.Request).Should().BeNull();
    }

    [Fact]
    public void A_configured_os_base_url_and_name_are_rendered_once()
    {
        var settings = Read(FullConfiguration());
        var first = settings.DocumentFor(new DefaultHttpContext().Request);
        var second = settings.DocumentFor(new DefaultHttpContext().Request);

        second.Should().BeSameAs(first);
    }

    // ---- H10, H11: headers and HEAD ----

    [Fact]
    public async Task H10_headers_are_the_same_whatever_the_origin()
    {
        await using var host = await DiscoveryHost.StartAsync(FullConfiguration());

        foreach (var origin in new[] { null, "https://os.acme.test", "https://attacker.test" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, InstanceDiscoveryEndpoint.Path);
            if (origin is not null) request.Headers.Add("Origin", origin);
            using var response = await host.Client.SendAsync(request);

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            response.Headers.CacheControl!.ToString().Should().Be("public, max-age=300");
            response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal("*");
            response.Headers.Contains("Access-Control-Allow-Credentials").Should().BeFalse();
            response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
            // The console headers still apply (UseConsoleSecurityHeaders) and leave Cache-Control on .json alone.
            response.Headers.Contains("Content-Security-Policy").Should().BeTrue();
            response.Headers.GetValues("X-Frame-Options").Should().Equal("DENY");
            response.Headers.Contains("Pragma").Should().BeFalse();
        }
    }

    [Fact]
    public async Task H11_head_returns_the_same_status_and_headers_with_no_body()
    {
        await using var host = await DiscoveryHost.StartAsync(FullConfiguration());

        using var get = await host.Client.GetAsync(InstanceDiscoveryEndpoint.Path);
        var getBody = await get.Content.ReadAsByteArrayAsync();
        using var head = await host.Client.SendAsync(new HttpRequestMessage(HttpMethod.Head, InstanceDiscoveryEndpoint.Path));

        head.StatusCode.Should().Be(HttpStatusCode.OK);
        (await head.Content.ReadAsByteArrayAsync()).Should().BeEmpty();
        head.Content.Headers.ContentLength.Should().Be(getBody.Length);
        head.Content.Headers.ContentType!.ToString().Should().Be(get.Content.Headers.ContentType!.ToString());
        head.Headers.CacheControl!.ToString().Should().Be("public, max-age=300");
        head.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal("*");
        head.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
    }

    // ---- C1, C6, C8: not configured ----

    [Fact]
    public async Task C1_C8_unset_required_fields_give_503_no_store_and_one_warning_naming_fields_only()
    {
        var configuration = FullConfiguration();
        configuration.Remove("FrontendRuntime:BLOCKS_PUBLIC_API_BASE_URL");
        configuration["FrontendRuntime:BLOCKS_IAM_BASE_URL"] = "http://iam.acme.test";
        configuration["FrontendRuntime:BLOCKS_X_BLOCKS_KEY"] = "__BLOCKS_X_BLOCKS_KEY__";
        await using var host = await DiscoveryHost.StartAsync(configuration);

        for (var i = 0; i < 3; i++)
        {
            using var response = await host.Client.GetAsync(InstanceDiscoveryEndpoint.Path);
            response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            response.Headers.CacheControl!.ToString().Should().Be("no-store");
            response.Content.Headers.ContentType!.ToString().Should().Be("application/json; charset=utf-8");
            (await response.Content.ReadAsStringAsync()).Should().Be(
                "{\"error\":\"discovery_not_configured\",\"missing\":[\"apiBaseUrl\",\"iamBaseUrl\",\"rootTenantId\"]}");
        }

        var warnings = host.Logs.Where(l => l.Level == LogLevel.Warning).ToList();
        warnings.Should().ContainSingle();
        warnings[0].Message.Should().Contain("apiBaseUrl, iamBaseUrl, rootTenantId")
            .And.NotContain("iam.acme.test").And.NotContain("__BLOCKS");
    }

    [Theory]
    [InlineData("gateway", "gateway")]
    [InlineData("os-host", "os-host")]
    [InlineData(" os-host ", "os-host")]
    [InlineData("", "gateway")]
    [InlineData("__BLOCKS_API_ROUTING__", "gateway")]
    public async Task Example_5_C6_api_routing_values(string configured, string expected)
    {
        var configuration = FullConfiguration();
        configuration["FrontendRuntime:BLOCKS_API_ROUTING"] = configured;
        await using var host = await DiscoveryHost.StartAsync(configuration);

        (await host.GetJsonAsync()).GetProperty("apiRouting").GetString().Should().Be(expected);
    }

    [Theory]
    [InlineData("direct")]
    [InlineData("Gateway")]
    [InlineData("os_host")]
    public async Task C6_an_unknown_api_routing_gives_503(string configured)
    {
        var configuration = FullConfiguration();
        configuration["FrontendRuntime:BLOCKS_API_ROUTING"] = configured;
        await using var host = await DiscoveryHost.StartAsync(configuration);

        using var response = await host.Client.GetAsync(InstanceDiscoveryEndpoint.Path);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await response.Content.ReadAsStringAsync()).Should().Be("{\"error\":\"discovery_not_configured\",\"missing\":[\"apiRouting\"]}");
    }

    // ---- C3, C4, C5, C12: methods, tenants and the rest of the pipeline ----

    [Fact]
    public async Task C3_example_6_tenant_key_and_tokens_are_ignored()
    {
        await using var host = await DiscoveryHost.StartAsync(FullConfiguration());
        var anonymous = await (await host.Client.GetAsync(InstanceDiscoveryEndpoint.Path)).Content.ReadAsStringAsync();

        using var request = new HttpRequestMessage(HttpMethod.Get, InstanceDiscoveryEndpoint.Path);
        request.Headers.Add("x-blocks-key", "anything");
        request.Headers.Add("Authorization", "Bearer not-a-token");
        using var response = await host.Client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be(anonymous);
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    [InlineData("PATCH")]
    public async Task C4_example_4_other_methods_get_405_with_allow(string method)
    {
        await using var host = await DiscoveryHost.StartAsync(FullConfiguration(), genesisStandIn: false);

        using var response = await host.Client.SendAsync(new HttpRequestMessage(new HttpMethod(method), InstanceDiscoveryEndpoint.Path));

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        response.Content.Headers.Allow.Should().BeEquivalentTo("GET", "HEAD");
    }

    [Fact]
    public async Task C5_C12_the_endpoint_runs_before_the_rest_of_the_pipeline_and_never_returns_the_shell()
    {
        await using var host = await DiscoveryHost.StartAsync(FullConfiguration());

        using var response = await host.Client.GetAsync(InstanceDiscoveryEndpoint.Path);
        using var shell = await host.Client.GetAsync("/some/console/route");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.Contains(DiscoveryHost.StandInHeader).Should().BeFalse("nothing after UseRouting runs for a short-circuit endpoint");
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        (await response.Content.ReadAsStringAsync()).Should().NotContain("<html");
        // The rest of the console is unchanged: the SPA shell for page routes, 404 for other file-like paths.
        shell.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        using var other = await host.Client.GetAsync("/.well-known/other.json");
        other.StatusCode.Should().Be(HttpStatusCode.NotFound);
        other.Headers.Contains(DiscoveryHost.StandInHeader).Should().BeTrue();
    }

    [Fact]
    public async Task C12_the_endpoint_is_short_circuit_and_excluded_from_descriptions()
    {
        await using var host = await DiscoveryHost.StartAsync(FullConfiguration());

        var endpoint = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == InstanceDiscoveryEndpoint.Path);

        // ShortCircuit() adds the (internal) ShortCircuitMetadata that EndpointRoutingMiddleware acts on.
        endpoint.Metadata.Should().Contain(m => m.GetType().Name == "ShortCircuitMetadata");
        endpoint.Metadata.GetMetadata<IExcludeFromDescriptionMetadata>()!.ExcludeFromDescription.Should().BeTrue();
        endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Should().BeEquivalentTo("GET", "HEAD");
    }

    // ---- C7: unexpected exception ----

    [Fact]
    public async Task C7_an_unexpected_exception_gives_500_and_is_logged_without_values()
    {
        var logger = new RecordingLogger();
        var handler = new InstanceDiscoveryHandler(
            () => throw new InvalidOperationException("secret-value-in-message"),
            logger);
        var context = new DefaultHttpContext();
        context.Request.Method = "GET";
        context.Response.Body = new MemoryStream();

        await handler.HandleAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        context.Response.Headers.CacheControl.ToString().Should().Be("no-store");
        context.Response.Body.Position = 0;
        (await new StreamReader(context.Response.Body).ReadToEndAsync()).Should().Be("{\"error\":\"server_error\"}");
        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error)
            .Which.Message.Should().Contain(nameof(InvalidOperationException)).And.NotContain("secret-value-in-message");
    }

    [Fact]
    public async Task C7_the_settings_are_read_again_after_a_failure_and_kept_after_a_success()
    {
        var reads = 0;
        var handler = new InstanceDiscoveryHandler(
            () => ++reads == 1 ? throw new InvalidOperationException("first read fails") : Read(FullConfiguration()),
            new RecordingLogger());

        var statuses = new List<int>();
        for (var i = 0; i < 3; i++)
        {
            var context = new DefaultHttpContext();
            context.Request.Method = "GET";
            context.Response.Body = new MemoryStream();
            await handler.HandleAsync(context);
            statuses.Add(context.Response.StatusCode);
        }

        statuses.Should().Equal(500, 200, 200);
        reads.Should().Be(2);
    }

    // ---- C11: once per process, size and timing ----

    [Fact]
    public async Task C11_configuration_is_read_once_and_the_body_stays_under_4_KiB()
    {
        var configuration = new CountingConfiguration(FullConfiguration());
        await using var host = await DiscoveryHost.StartAsync(configuration);

        using (var first = await host.Client.GetAsync(InstanceDiscoveryEndpoint.Path))
        {
            first.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        // Every read so far: the host's own (console security headers) and the endpoint's first build.
        var readsAfterFirstRequest = new Dictionary<string, int>(configuration.Reads, StringComparer.Ordinal);
        readsAfterFirstRequest.Should().ContainKey("FrontendRuntime:BLOCKS_PUBLIC_API_BASE_URL");

        var timings = new List<double>(1000);
        var size = 0;
        for (var i = 0; i < 1000; i++)
        {
            var started = Stopwatch.GetTimestamp();
            using var response = await host.Client.GetAsync(InstanceDiscoveryEndpoint.Path);
            var body = await response.Content.ReadAsByteArrayAsync();
            timings.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            size = body.Length;
        }

        configuration.Reads.Should().BeEquivalentTo(readsAfterFirstRequest, "the configuration part is built once, on the first request");
        size.Should().BeLessThan(4096);

        timings.Sort();
        output.WriteLine(
            $"C11: body {size} bytes; 1000 requests in the test host: p50 {timings[499]:F3} ms, p95 {timings[949]:F3} ms, max {timings[^1]:F3} ms (reported, not gated)");
    }

    // ---- helpers ----

    private static InstanceDiscoverySettings Read(Dictionary<string, string?> configuration) =>
        InstanceDiscoverySettings.Read(new ConfigurationBuilder().AddInMemoryCollection(configuration).Build(), _ => null);

    /// <summary>
    /// The os host's order around the endpoint (Program.cs): forwarded headers, console security headers, SPA
    /// fallback, static files, <c>UseRouting</c>, then a stand-in for Genesis's middleware that answers every request
    /// it sees with 404 and <see cref="StandInHeader"/> (the SPA fallback then serves the shell for page routes).
    /// </summary>
    private sealed class DiscoveryHost : IAsyncDisposable
    {
        public const string StandInHeader = "X-Genesis-Stand-In";

        private readonly IHost _host;
        private readonly string _webRoot;
        private readonly RecordingLoggerProvider _logs;

        private DiscoveryHost(IHost host, string webRoot, HttpClient client, RecordingLoggerProvider logs)
        {
            _host = host;
            _webRoot = webRoot;
            Client = client;
            _logs = logs;
        }

        public HttpClient Client { get; }

        public IServiceProvider Services => _host.Services;

        public IReadOnlyList<(LogLevel Level, string Message)> Logs => _logs.Logger.Entries;

        public static Task<DiscoveryHost> StartAsync(
            Dictionary<string, string?> configuration,
            Dictionary<string, string?>? environment = null,
            string baseAddress = "https://os.acme.test",
            string? remoteIp = null,
            bool genesisStandIn = true) =>
            StartAsync(new ConfigurationBuilder().AddInMemoryCollection(configuration).Build(), environment, baseAddress, remoteIp, genesisStandIn);

        public static async Task<DiscoveryHost> StartAsync(
            IConfiguration configuration,
            Dictionary<string, string?>? environment = null,
            string baseAddress = "https://os.acme.test",
            string? remoteIp = null,
            bool genesisStandIn = true)
        {
            var webRoot = Path.Combine(Path.GetTempPath(), "discovery-tests-" + Guid.NewGuid().ToString("N")[..12]);
            Directory.CreateDirectory(webRoot);
            await File.WriteAllTextAsync(Path.Combine(webRoot, "index.html"), ApiFactory.StubIndexHtml);
            var template = await SpaShell.ReadTemplateAsync(webRoot);
            var logs = new RecordingLoggerProvider();

            var host = await new HostBuilder()
                .ConfigureWebHost(web => web.UseTestServer()
                    .UseWebRoot(webRoot)
                    .ConfigureLogging(logging => logging.ClearProviders().AddProvider(logs))
                    .ConfigureServices(services =>
                    {
                        services.AddSingleton(configuration);
                        services.AddRouting();
                        services.AddBlocksForwardedHeaders(configuration);
                    })
                    .Configure(app =>
                    {
                        if (remoteIp is not null)
                        {
                            app.Use((context, next) =>
                            {
                                context.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp);
                                return next(context);
                            });
                        }

                        app.UseBlocksForwardedHeaders();
                        app.UseConsoleSecurityHeaders();
                        app.MapSpaFallback(template!);
                        app.UseStaticFiles();
                        app.UseRouting();
                        if (genesisStandIn)
                        {
                            app.Use((HttpContext context, RequestDelegate _) =>
                            {
                                context.Response.Headers[StandInHeader] = "ran";
                                context.Response.StatusCode = StatusCodes.Status404NotFound;
                                return Task.CompletedTask;
                            });
                        }

                        app.UseEndpoints(endpoints => endpoints.MapInstanceDiscovery(
                            key => environment is not null && environment.TryGetValue(key, out var value) ? value : null));
                    }))
                .StartAsync();

            var client = host.GetTestClient();
            client.BaseAddress = new Uri(baseAddress);
            return new DiscoveryHost(host, webRoot, client, logs);
        }

        public async Task<JsonElement> GetJsonAsync(params (string Name, string Value)[] headers)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, InstanceDiscoveryEndpoint.Path);
            foreach (var (name, value) in headers)
            {
                request.Headers.Add(name, value);
            }

            using var response = await Client.SendAsync(request);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return document.RootElement.Clone();
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _host.StopAsync();
            _host.Dispose();
            try
            {
                Directory.Delete(_webRoot, recursive: true);
            }
            catch (IOException)
            {
                // best effort
            }
        }
    }

    /// <summary>Configuration that counts reads per key.</summary>
    private sealed class CountingConfiguration(Dictionary<string, string?> values) : IConfiguration
    {
        private readonly IConfiguration _inner = new ConfigurationBuilder().AddInMemoryCollection(values).Build();

        public ConcurrentDictionary<string, int> Reads { get; } = new(StringComparer.Ordinal);

        public string? this[string key]
        {
            get
            {
                Reads.AddOrUpdate(key, 1, (_, count) => count + 1);
                return _inner[key];
            }
            set => _inner[key] = value;
        }

        public IConfigurationSection GetSection(string key) => new CountingSection(this, key);

        public IEnumerable<IConfigurationSection> GetChildren() => _inner.GetChildren();

        public Microsoft.Extensions.Primitives.IChangeToken GetReloadToken() => _inner.GetReloadToken();

        private sealed class CountingSection(CountingConfiguration root, string path) : IConfigurationSection
        {
            public string? this[string key]
            {
                get => root[ConfigurationPath.Combine(path, key)];
                set => root[ConfigurationPath.Combine(path, key)] = value;
            }

            public string Key => ConfigurationPath.GetSectionKey(path);

            public string Path => path;

            public string? Value
            {
                get => root[path];
                set => root[path] = value;
            }

            public IConfigurationSection GetSection(string key) => new CountingSection(root, ConfigurationPath.Combine(path, key));

            public IEnumerable<IConfigurationSection> GetChildren() => root._inner.GetSection(path).GetChildren();

            public Microsoft.Extensions.Primitives.IChangeToken GetReloadToken() => root.GetReloadToken();
        }
    }

    private sealed class RecordingLoggerProvider : ILoggerProvider
    {
        public RecordingLogger Logger { get; } = new();

        public ILogger CreateLogger(string categoryName) => Logger;

        public void Dispose()
        {
            // nothing to release
        }
    }
}

/// <summary>Keeps every log entry's level and rendered message.</summary>
internal sealed class RecordingLogger : ILogger
{
    private readonly ConcurrentQueue<(LogLevel Level, string Message)> _entries = new();

    public IReadOnlyList<(LogLevel Level, string Message)> Entries => [.. _entries];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        _entries.Enqueue((logLevel, formatter(state, exception) + (exception is null ? string.Empty : " " + exception)));
    }
}

/// <summary>
/// The endpoint in the real Api (<c>Program.cs</c>, Genesis's middleware included). The test host's configuration
/// document has no public API URL or root tenant, so they are set as <c>FrontendRuntime__</c> environment variables
/// before the first discovery request (the document is read on the first request and kept), and put back afterwards.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class InstanceDiscoveryApiHostTests : IDisposable
{
    private const string ApiBaseUrl = "https://api.discovery.test";
    private const string RootTenantId = "1a2b3c4d5e6f708192a3b4c5d6e7f809";

    private static readonly string[] _variables = ["FrontendRuntime__BLOCKS_PUBLIC_API_BASE_URL", "FrontendRuntime__BLOCKS_X_BLOCKS_KEY"];
    private readonly Dictionary<string, string?> _previous = new(StringComparer.Ordinal);
    private readonly ApiFactory _api;

    public InstanceDiscoveryApiHostTests(ApiFactory api)
    {
        _api = api;
        foreach (var name in _variables)
        {
            _previous[name] = Environment.GetEnvironmentVariable(name);
        }

        Environment.SetEnvironmentVariable(_variables[0], ApiBaseUrl);
        Environment.SetEnvironmentVariable(_variables[1], RootTenantId);
    }

    public void Dispose()
    {
        foreach (var (name, value) in _previous)
        {
            Environment.SetEnvironmentVariable(name, value);
        }
    }

    [Fact]
    public async Task H1_H4_C3_C12_anonymous_document_through_the_real_pipeline_with_an_allowed_origin_and_a_tenant_key()
    {
        using var client = _api.CreateTenantClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, InstanceDiscoveryEndpoint.Path);
        // An origin Genesis's CORS allows (with credentials) for the tenant, a tenant key and a token that would fail.
        request.Headers.Add("Origin", ApiFactory.OtherOrigin);
        request.Headers.Add("x-blocks-key", "00000000000000000000000000000000");
        request.Headers.Add("Authorization", "Bearer not-a-valid-token");

        using var response = await client.SendAsync(request);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var json = document.RootElement;

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal("*");
        response.Headers.Contains("Access-Control-Allow-Credentials").Should().BeFalse();
        response.Headers.CacheControl!.ToString().Should().Be("public, max-age=300");
        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        response.Headers.Contains("Content-Security-Policy").Should().BeTrue();
        json.GetProperty("apiBaseUrl").GetString().Should().Be(ApiBaseUrl, "BLOCKS_API_BASE_URL (https://os.test here) is never read");
        json.GetProperty("iamBaseUrl").GetString().Should().Be("https://iam.test");
        json.GetProperty("rootTenantId").GetString().Should().Be(RootTenantId);
        json.GetProperty("clients").GetProperty("console").GetString().Should().Be("os-client");
        // http://os.test: not https, not localhost, and no trusted proxy (example 7).
        json.GetProperty("osBaseUrl").ValueKind.Should().Be(JsonValueKind.Null);
        json.GetProperty("name").GetString().Should().Be(ApiFactory.TenantHost);
    }

    [Fact]
    public async Task C3_a_host_of_no_tenant_gets_the_same_answer()
    {
        // A host that belongs to no tenant: Genesis's tenant validation would refuse it.
        using var unknown = _api.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("http://probe.unknown.test"),
            AllowAutoRedirect = false,
        });

        using var response = await unknown.GetAsync(InstanceDiscoveryEndpoint.Path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Contain("\"rootTenantId\":\"" + RootTenantId + "\"");
    }

    [Fact]
    public async Task C4_post_gets_405_with_allow_in_the_real_pipeline()
    {
        using var client = _api.CreateTenantClient();

        using var response = await client.PostAsync(InstanceDiscoveryEndpoint.Path, new StringContent("{}"));

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        response.Content.Headers.Allow.Should().BeEquivalentTo("GET", "HEAD");
    }

    [Fact]
    public async Task C9_the_console_and_the_other_well_known_paths_are_unchanged()
    {
        using var client = _api.CreateTenantClient();

        using var shell = await client.GetAsync("/projects");
        using var other = await client.GetAsync("/.well-known/other.json");

        shell.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        other.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public void C12_registered_short_circuit_and_in_no_swagger_document()
    {
        var endpoint = _api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == InstanceDiscoveryEndpoint.Path);

        // ShortCircuit() adds the (internal) ShortCircuitMetadata that EndpointRoutingMiddleware acts on.
        endpoint.Metadata.Should().Contain(m => m.GetType().Name == "ShortCircuitMetadata");
        endpoint.Metadata.GetMetadata<IExcludeFromDescriptionMetadata>()!.ExcludeFromDescription.Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(SwaggerDocuments))]
    public async Task C12_no_swagger_document_lists_the_path(string documentName)
    {
        using var client = _api.CreateTenantClient();

        var document = await client.GetStringAsync($"/swagger/{documentName}/swagger.json");

        document.Should().NotContain(".well-known");
    }

    public static TheoryData<string> SwaggerDocuments => [.. Blocks.Hosting.Routing.Areas.All.Order(StringComparer.Ordinal), "v1"];
}
