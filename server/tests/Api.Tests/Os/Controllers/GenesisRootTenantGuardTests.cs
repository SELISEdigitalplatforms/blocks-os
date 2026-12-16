using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using Blocks.Genesis;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests.Os.Controllers;

/// <summary>
/// Genesis's root tenant guard (Genesis.OS 4.7.2) in the os Api's real pipeline: a plain token of the root tenant is
/// refused on an endpoint that is neither marked <see cref="RootConsoleApiAttribute"/> nor guarded by the os
/// <c>[RootTenantGuard]</c>. <see cref="ApiFactory"/> runs the guard in Enforce (deployments default to Audit) and lets a
/// test make the test tenant the root tenant through the tenant lookup.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class GenesisRootTenantGuardTests(ApiFactory api)
{
    // A protected endpoint with no [RootConsoleApi] and no os [RootTenantGuard].
    private const string UnmarkedPath = "/api/logic/Notification/Gets";
    private const string AnonymousPath = "/api/os/Version";
    private const string GuardRefusal = "Root_Tenant_Token_Not_Allowed";

    // As a real call: the tenant's own key with its own token (without the key Genesis would read the call as
    // a root token acting on another tenant, which its onboarding allow-list answers before this guard).
    private HttpClient SignedInClient()
    {
        var client = api.CreateTenantClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.TestToken());
        client.DefaultRequestHeaders.Add("x-blocks-key", api.TenantId);
        return client;
    }

    private IDisposable TestTenantIsRoot()
    {
        var real = ((ForwardingProxy<ITenants>)(object)api.Services.GetRequiredService<ITenants>()).Inner;
        return TestOverrides.Use<ITenants>(new RootTestTenant(real, api.TenantId));
    }

    [Fact]
    public async Task A_plain_root_token_is_refused_by_genesis_on_an_unmarked_endpoint()
    {
        using var _ = TestTenantIsRoot();
        using var client = SignedInClient();

        using var response = await client.GetAsync(UnmarkedPath);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().Contain(GuardRefusal);
    }

    [Fact]
    public async Task The_same_endpoint_is_not_touched_on_a_non_root_tenant()
    {
        using var client = SignedInClient();

        using var response = await client.GetAsync(UnmarkedPath);

        response.StatusCode.Should().NotBe(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().NotContain(GuardRefusal);
    }

    [Fact]
    public async Task An_anonymous_endpoint_stays_open_on_the_root_tenant()
    {
        using var _ = TestTenantIsRoot();
        using var client = SignedInClient();

        using var response = await client.GetAsync(AnonymousPath);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>The real tenant lookup, with the test tenant flagged as the root tenant (a copy; the cache is untouched).</summary>
    private sealed class RootTestTenant(ITenants inner, string rootTenantId) : ITenants
    {
        private static readonly MethodInfo Clone =
            typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;

        public Tenant? GetTenantByID(string tenantId)
        {
            var tenant = inner.GetTenantByID(tenantId);
            if (tenant is null || !string.Equals(tenantId, rootTenantId, StringComparison.Ordinal))
            {
                return tenant;
            }

            var root = (Tenant)Clone.Invoke(tenant, null)!;
            root.IsRootTenant = true;
            return root;
        }

        public Tenant? GetTenantByApplicationDomain(string appName) => inner.GetTenantByApplicationDomain(appName);

        public Dictionary<string, (string, string)> GetTenantDatabaseConnectionStrings() =>
            inner.GetTenantDatabaseConnectionStrings();

        public (string?, string?) GetTenantDatabaseConnectionString(string tenantId) =>
            inner.GetTenantDatabaseConnectionString(tenantId);

        public JwtTokenParameters? GetTenantTokenValidationParameter(string tenantId) =>
            inner.GetTenantTokenValidationParameter(tenantId);

        public Task UpdateTenantVersionAsync(TenantCacheUpdateMessage cacheUpdate) =>
            inner.UpdateTenantVersionAsync(cacheUpdate);
    }
}
