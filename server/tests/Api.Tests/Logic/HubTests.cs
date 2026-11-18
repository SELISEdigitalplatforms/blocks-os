using System.Net.WebSockets;
using System.Text;
using Api.Composition;
using Blocks.Hosting.Routing;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests.Logic;

/// <summary>
/// logic's Genesis notification hub (design §7.1): <c>/api/logic/notificationHub</c>, reached over a WebSocket, and from
/// the old path the os console and <c>@seliseblocks/genesis-os</c> open (<c>${BLOCKS_LOGIC_BASE_URL}/api/NotificationHub</c>,
/// capital N), which the legacy rewrite sends to the logic hub. Genesis's tenant validation covers it: a connection from
/// a host that is no tenant's application domain, without <c>x-blocks-key</c>, is refused before the hub runs, and so is
/// one without a token. The SignalR JSON handshake is spoken by hand (no client package): the hub answering <c>{}</c>
/// proves the connection reached it.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class HubTests(ApiFactory api)
{
    private const char RecordSeparator = '\u001e';

    /// <summary>
    /// Connects as <c>@seliseblocks/genesis-os</c> does: WebSockets only, no negotiation, the blocks key in the query
    /// (<c>?x-blocks-key=</c>), and the IAM token in the host cookie, which a same-origin browser upgrade carries.
    /// </summary>
    private async Task<WebSocket> ConnectAsync(string host, string path, string? token, string? blocksKey = "", string? origin = null)
    {
        var client = api.Server.CreateWebSocketClient();
        client.ConfigureRequest = request =>
        {
            request.Headers.Origin = origin ?? "https://" + host; // the console is served over https; Genesis checks the Origin against the tenant's https domain
            if (token is not null) request.Headers.Cookie = $"{host}={token}";
        };
        var key = blocksKey == "" ? api.TenantId : blocksKey;
        var query = key is null ? string.Empty : "?x-blocks-key=" + Uri.EscapeDataString(key);
        return await client.ConnectAsync(new Uri($"ws://{host}{path}{query}"), CancellationToken.None);
    }

    private static async Task<string> HandshakeAsync(WebSocket socket)
    {
        var handshake = Encoding.UTF8.GetBytes("{\"protocol\":\"json\",\"version\":1}" + RecordSeparator);
        await socket.SendAsync(handshake, WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);

        var buffer = new byte[4096];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var received = await socket.ReceiveAsync(buffer, timeout.Token);
        return Encoding.UTF8.GetString(buffer, 0, received.Count);
    }

    [Theory]
    [InlineData(LogicArea.NotificationHubPath)]
    // The old path (genesis-os uses a capital N): the legacy rewrite sends it to the logic hub.
    [InlineData("/api/NotificationHub")]
    [InlineData("/api/notificationHub")]
    public async Task The_hub_accepts_a_tenant_users_WebSocket_and_answers_the_handshake(string path)
    {
        using var socket = await ConnectAsync(ApiFactory.TenantHost, path, api.IssueJwt());

        socket.State.Should().Be(WebSocketState.Open);
        (await HandshakeAsync(socket)).Should().Be("{}" + RecordSeparator, "the hub accepted the SignalR handshake");
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
    }

    [Theory]
    [InlineData(LogicArea.NotificationHubPath)]
    [InlineData("/api/NotificationHub")]
    public async Task A_host_that_is_no_tenants_domain_is_refused_by_tenant_validation(string path)
    {
        var connect = () => ConnectAsync("not-a-tenant.test", path, api.IssueJwt(), blocksKey: null);

        (await connect.Should().ThrowAsync<InvalidOperationException>())
            .Which.Message.Should().MatchRegex("status code: 4\\d\\d", "the upgrade is refused before the hub runs");
    }

    /// <summary>
    /// What tenant validation adds for a WebSocket is the Origin check: a valid blocks key and a valid cookie from a
    /// foreign Origin must be refused (cross-site WebSocket hijacking). The upper-case path checks that the prefix
    /// match for the rewritten old path does not depend on the path's case.
    /// </summary>
    [Theory]
    [InlineData(LogicArea.NotificationHubPath)]
    [InlineData("/api/NotificationHub")]
    [InlineData("/api/NOTIFICATIONHUB")]
    public async Task A_valid_key_and_cookie_from_a_foreign_Origin_is_refused(string path)
    {
        var connect = () => ConnectAsync(ApiFactory.TenantHost, path, api.IssueJwt(), origin: "https://evil.test");

        (await connect.Should().ThrowAsync<InvalidOperationException>())
            .Which.Message.Should().MatchRegex("status code: 4\\d\\d", "the upgrade is refused before the hub runs");
    }

    [Fact]
    public async Task A_connection_without_a_token_is_refused()
    {
        var connect = () => ConnectAsync(ApiFactory.TenantHost, LogicArea.NotificationHubPath, token: null);

        (await connect.Should().ThrowAsync<InvalidOperationException>())
            .Which.Message.Should().Contain("401");
    }

    [Fact]
    public void The_hub_endpoints_keep_a_display_name_tenant_validation_covers_and_the_old_path_resolves_to_logic()
    {
        var hub = api.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith(LogicArea.NotificationHubPath, StringComparison.OrdinalIgnoreCase))
            .ToList();
        hub.Should().NotBeEmpty();
        hub.Should().OnlyContain(e => e.DisplayName!.Contains("Controller", StringComparison.Ordinal));

        var resolver = api.Services.GetRequiredService<LegacyOsRouteResolver>();
        foreach (var method in new[] { "GET", "POST" })
        {
            resolver.ResolveArea(method, new PathString("/api/NotificationHub")).Should().Be(Areas.Logic);
            resolver.ResolveArea(method, new PathString("/api/notificationhub/negotiate")).Should().Be(Areas.Logic);
        }
    }
}
