using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Blocks.Genesis;
using FluentAssertions;
using Identifier.DomainService.Access.Transfer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Identifier.DomainService.Tests.Access;

/// <summary>Which token and project key an IAM transfer call carries, and how the settings calls read IAM's answers.</summary>
public sealed class IamTransferClientTests : IDisposable
{
    private readonly RecordingHandler _handler = new();
    private readonly Mock<IDelegatedTokenProvider> _tokens = new();
    private readonly HttpContextAccessor _incoming = new() { HttpContext = new DefaultHttpContext() };

    public IamTransferClientTests()
    {
        _incoming.HttpContext!.Request.Headers.Authorization = "Bearer request-token";
        _incoming.HttpContext.Request.Headers["X-Blocks-Key"] = "api-tenant";
        _tokens.Setup(t => t.GetTokenAsync(It.IsAny<CancellationToken>())).ReturnsAsync("grant-token");
        TestBlocksContext.Set(tenantId: "target-tenant");
    }

    public void Dispose()
    {
        DelegatedTokenContext.Clear();
        TestBlocksContext.Clear();
        _handler.Dispose();
    }

    private IamTransferClient Sut(IDelegatedTokenProvider? tokens)
    {
        var services = new ServiceCollection();
        services.AddHttpClient(IamTransferClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _handler);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FrontendRuntime:BLOCKS_IAM_BASE_URL"] = "https://iam.example.com" })
            .Build();
        return new IamTransferClient(services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>(), configuration, _incoming, tokens);
    }

    [Fact]
    public async Task With_a_grant_the_call_carries_the_grant_token_and_the_context_tenant()
    {
        DelegatedTokenContext.Set("dg_" + new string('a', 64));

        await Sut(_tokens.Object).GetMfaConfigAsync(CancellationToken.None);

        _handler.Authorization.Should().Be("Bearer grant-token");
        _handler.Key.Should().Be("target-tenant");
    }

    [Fact]
    public async Task Without_a_grant_the_call_carries_the_incoming_request_token_and_key()
    {
        await Sut(_tokens.Object).GetMfaConfigAsync(CancellationToken.None);

        _handler.Authorization.Should().Be("Bearer request-token");
        _handler.Key.Should().Be("api-tenant");
        _tokens.Verify(t => t.GetTokenAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task With_a_grant_but_no_token_provider_the_call_keeps_the_incoming_request_token()
    {
        DelegatedTokenContext.Set("dg_" + new string('b', 64));

        await Sut(null).GetMfaConfigAsync(CancellationToken.None);

        _handler.Authorization.Should().Be("Bearer request-token");
        _handler.Key.Should().Be("api-tenant");
    }

    [Fact]
    public async Task The_settings_calls_use_iams_endpoints_and_read_its_answers()
    {
        var sut = Sut(null);

        _handler.Answer = """{"template":{"layout":{"showAnimationPanel":false}}}""";
        (await sut.GetOidcTemplateAsync(CancellationToken.None))!.ToJsonString().Should().Be("""{"layout":{"showAnimationPanel":false}}""");
        _handler.Last.Should().Be("GET https://iam.example.com/api/oidc-template");

        // IAM answers the MFA save with the saved settings, not isSuccess.
        _handler.Answer = """{"enableMfa":true}""";
        (await sut.SaveMfaConfigAsync(new JsonObject { ["enableMfa"] = true }, CancellationToken.None)).IsSuccess.Should().BeTrue();
        _handler.Last.Should().Be("POST https://iam.example.com/api/mfa/config");

        _handler.Answer = """{"isSuccess":false,"errors":{"PasswordStrengthCheckerRegex":"bad"}}""";
        var refused = await sut.SaveAuthConfigAsync(new JsonObject(), CancellationToken.None);
        refused.IsSuccess.Should().BeFalse();
        refused.Errors.Should().ContainKey("PasswordStrengthCheckerRegex");
        _handler.Last.Should().Be("POST https://iam.example.com/api/auth/config");

        _handler.Answer = """{"isSuccess":true}""";
        (await sut.SaveOidcTemplateAsync(new JsonObject(), CancellationToken.None)).IsSuccess.Should().BeTrue();
        _handler.Last.Should().Be("PUT https://iam.example.com/api/oidc-template");
    }

    [Fact]
    public async Task Iams_mfa_refusal_while_api_verification_rules_need_it_is_read_with_its_count()
    {
        var sut = Sut(null);
        _handler.Status = HttpStatusCode.Conflict;
        _handler.Answer = """{"error":"mfa_required_by_api_rules","count":3}""";

        var refused = await sut.SaveMfaConfigAsync(new JsonObject { ["enableMfa"] = false }, CancellationToken.None);

        refused.IsSuccess.Should().BeFalse();
        refused.Errors.Should().Equal(new Dictionary<string, string> { [IamTransferClient.MfaRequiredByApiRules] = "3" });
    }

    [Theory]
    [InlineData("""{"isSuccess":false,"errors":{"enabled":"bad"}}""", "enabled")]
    [InlineData("""{"error":{"nested":true},"count":"x"}""", null)]
    [InlineData("""{"error":" "}""", null)]
    [InlineData("not json", null)]
    public async Task Other_refusals_are_read_as_before(string answer, string? errorKey)
    {
        var sut = Sut(null);
        _handler.Status = HttpStatusCode.BadRequest;
        _handler.Answer = answer;

        var refused = await sut.SaveMfaConfigAsync(new JsonObject(), CancellationToken.None);

        refused.IsSuccess.Should().BeFalse();
        if (errorKey is null) refused.Errors.Should().BeNull();
        else refused.Errors.Should().ContainKey(errorKey);
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public string Answer { get; set; } = """{"data":[],"totalCount":0}""";

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public string? Authorization { get; private set; }

        public string? Key { get; private set; }

        public string? Last { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Authorization = request.Headers.TryGetValues("Authorization", out var auth) ? auth.Single() : null;
            Key = request.Headers.TryGetValues("X-Blocks-Key", out var key) ? key.Single() : null;
            Last = $"{request.Method} {request.RequestUri}";
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Answer, Encoding.UTF8, "application/json") });
        }
    }
}
