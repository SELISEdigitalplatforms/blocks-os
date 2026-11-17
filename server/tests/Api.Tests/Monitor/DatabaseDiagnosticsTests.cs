using System.Net;
using Api.Composition;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Api.Tests.Monitor;

/// <summary>
/// monitor's <c>/health/databases</c> (old host: mapped before Genesis's middleware, no tenant, no token) is
/// <c>GET /api/monitor/health/databases</c> now (design §7.1), still answered without a tenant or a token.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class DatabaseDiagnosticsTests(ApiFactory api)
{
    [Fact]
    public async Task Answers_without_tenant_or_token()
    {
        // A host that belongs to no tenant: Genesis's tenant validation would refuse it.
        using var client = api.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("http://probe.unknown.test"),
            AllowAutoRedirect = false,
        });

        using var response = await client.GetAsync(MonitorArea.DatabaseDiagnosticsPath);

        response.StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.ServiceUnavailable);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");
        (await response.Content.ReadAsStringAsync()).Should().Contain("isHealthy");
    }

    [Fact]
    public void Form_limit_is_the_old_hosts()
    {
        MonitorArea.FormLimitBytes.Should().Be(15 * 1024 * 1024);
    }
}
