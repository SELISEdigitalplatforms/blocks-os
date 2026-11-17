using Blocks.Hosting.Web;
using FluentAssertions;
using Microsoft.Extensions.Configuration;

namespace Api.Tests.Hosting;

/// <summary>
/// The SPA's CSP. Two things went wrong with the first version of this policy and both are
/// pinned here: the host list was hardcoded to <c>dev-*</c>, and <c>style-src 'self'</c>
/// blocked the inline <c>&lt;style&gt;</c> elements the UI libraries inject at runtime, which
/// left the login page rendering unusable. Those elements now carry a per-request nonce.
/// </summary>
public class ContentSecurityPolicyTests
{
    private static IConfiguration Config(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    // ---------- Origins follow configuration, not the code ----------

    [Fact]
    public void Build_AllowsFramesAndMediaFromTheHostOnly_AndNoBlobUrlsByDefault()
    {
        var policy = ContentSecurityPolicy.Build(Config(new()));

        // File previews load the pre-signed storage URL itself (Csp:ExtraFrameSrc / ExtraMediaSrc), never a blob: URL.
        Directive(policy, "frame-src").Should().Be("frame-src 'self'");
        Directive(policy, "media-src").Should().Be("media-src 'self'");
        // Vite emits Monaco's `?worker` imports as same-origin files, so workers fall back to script-src 'self';
        // no worker-src directive, and no blob: workers.
        policy.Should().NotContain("worker-src");
    }

    [Fact]
    public void Build_AddsTheConfiguredExtraFrameAndMediaOrigins()
    {
        var policy = ContentSecurityPolicy.Build(Config(new()
        {
            ["Csp:ExtraFrameSrc"] = "https://files.example.com/preview https://viewer.example.com",
            ["Csp:ExtraMediaSrc"] = "https://cdn.example.com/video.mp4",
        }));

        Directive(policy, "frame-src").Should().Be("frame-src 'self' https://files.example.com https://viewer.example.com");
        Directive(policy, "media-src").Should().Be("media-src 'self' https://cdn.example.com");
    }

    [Fact]
    public void Build_IgnoresAMalformedExtraFrameSource()
    {
        var policy = ContentSecurityPolicy.Build(Config(new() { ["Csp:ExtraFrameSrc"] = "javascript:alert(1); script-src *" }));

        Directive(policy, "frame-src").Should().Be("frame-src 'self'");
        Directive(policy, "script-src").Should().Be("script-src 'self'");
    }

    [Fact]
    public void Build_UsesTheConfiguredEnvironmentsHosts()
    {
        var policy = ContentSecurityPolicy.Build(Config(new()
        {
            ["FrontendRuntime:BLOCKS_IAM_BASE_URL"] = "https://iam.example.com",
            ["FrontendRuntime:BLOCKS_API_BASE_URL"] = "https://api.example.com",
            ["FrontendRuntime:BLOCKS_OS_BASE_URL"] = "https://os.example.com",
        }));

        policy.Should().Contain("https://iam.example.com");
        policy.Should().Contain("https://api.example.com");
        policy.Should().Contain("https://os.example.com");
    }

    [Fact]
    public void Build_NamesNoEnvironmentItWasNotConfiguredWith()
    {
        // The regression this class exists for. A hardcoded dev host list meant the policy was
        // right on dev and would have stopped the SPA reaching its own IAM on stg and prod.
        var policy = ContentSecurityPolicy.Build(Config(new()
        {
            ["FrontendRuntime:BLOCKS_IAM_BASE_URL"] = "https://stg-iam.blocksdevelopers.com",
            ["FrontendRuntime:BLOCKS_OS_BASE_URL"] = "https://stg-os.blocksdevelopers.com",
        }));

        policy.Should().Contain("https://stg-iam.blocksdevelopers.com");
        policy.Should().NotContain("dev-iam");
        policy.Should().NotContain("dev-os");
    }

    [Fact]
    public void Build_RestrictsFormActionToTheIdentityAndAppHosts()
    {
        var policy = ContentSecurityPolicy.Build(Config(new()
        {
            ["FrontendRuntime:BLOCKS_IAM_BASE_URL"] = "https://iam.example.com",
            ["FrontendRuntime:BLOCKS_OS_BASE_URL"] = "https://os.example.com",
            ["FrontendRuntime:BLOCKS_DATA_BASE_URL"] = "https://data.example.com",
        }));

        var formAction = Directive(policy, "form-action");
        formAction.Should().Contain("https://iam.example.com");
        formAction.Should().Contain("https://os.example.com");
        // A login POST has no business going to the data service.
        formAction.Should().NotContain("https://data.example.com");
    }

    [Fact]
    public void Build_CarriesOriginsNoRuntimeKeyDescribes()
    {
        var policy = ContentSecurityPolicy.Build(Config(new()
        {
            ["Csp:ExtraConnectSrc"] = "https://code.example.com https://extra.example.com",
            ["Csp:ExtraImgSrc"] = "https://cdn.example.com",
        }));

        Directive(policy, "connect-src").Should().Contain("https://code.example.com")
            .And.Contain("https://extra.example.com");
        Directive(policy, "img-src").Should().Contain("https://cdn.example.com");
    }

    [Fact]
    public void Build_AllowsTheNotificationHubWebSocket()
    {
        // An https: source does not match a wss: URL, so listing only https://logic left the
        // browser refusing the SignalR socket and every live notification silently dropped.
        var policy = ContentSecurityPolicy.Build(Config(new()
        {
            ["FrontendRuntime:BLOCKS_LOGIC_BASE_URL"] = "https://logic.example.com/",
        }));

        Directive(policy, "connect-src").Should().Contain("https://logic.example.com")
            .And.Contain("wss://logic.example.com");
    }

    [Theory]
    [InlineData("https://logic.example.com/api", "wss://logic.example.com")]
    [InlineData("wss://logic.example.com/hub", "wss://logic.example.com")]
    [InlineData("not a url", null)]
    public void ToWebSocketOrigin_MapsTheSchemeAndDropsThePath(string value, string? expected)
    {
        ContentSecurityPolicy.ToWebSocketOrigin(value).Should().Be(expected);
    }

    [Theory]
    [InlineData("http://localhost:5001")]
    [InlineData("HTTP://logic.example.com/api")]
    public void ToWebSocketOrigin_RefusesPlainHttpHosts(string value)
    {
        // Only encrypted sockets are allowed; an http host must not widen connect-src to an
        // unencrypted socket.
        ContentSecurityPolicy.ToWebSocketOrigin(value).Should().BeNull();
    }

    [Fact]
    public void Build_AddsNoUnencryptedSocketForAnHttpHost()
    {
        var policy = ContentSecurityPolicy.Build(Config(new()
        {
            ["FrontendRuntime:BLOCKS_LOGIC_BASE_URL"] = "http://logic.example.com/",
        }));

        var connectSrc = Directive(policy, "connect-src");
        connectSrc.Should().Contain("http://logic.example.com");
        connectSrc.Should().NotContain("ws:");
    }

    [Fact]
    public void Build_WithNoConfiguration_StillProducesASelfOnlyPolicy()
    {
        var policy = ContentSecurityPolicy.Build(Config(new()));

        policy.Should().Contain("default-src 'self';");
        policy.Should().Contain("connect-src 'self';");
    }

    // ---------- Inline styles ----------

    [Fact]
    public void Policy_AllowsStyleElementsOnlyWithTheNonce()
    {
        // Radix/vaul/sonner/cmdk inject <style> elements at runtime. Under plain style-src
        // 'self' they were blocked and the login page rendered 2809px tall. They now carry the
        // per-request nonce (stamped by /csp-nonce.js), so 'unsafe-inline' is not needed.
        var policy = ContentSecurityPolicy.BuildPolicy([], [], []);

        Directive(policy, "style-src").Should()
            .Be($"style-src 'self' 'nonce-{ContentSecurityPolicy.StyleNoncePlaceholder}'");
        Directive(policy, "style-src").Should().NotContain("unsafe-inline");
    }

    [Fact]
    public void Policy_KeepsStyleAttributesThroughStyleSrcAttrOnly()
    {
        // Email bodies and mailcraft blocks use style attributes, which cannot carry a nonce.
        var policy = ContentSecurityPolicy.BuildPolicy([], [], []);

        Directive(policy, "style-src-attr").Should().Be("style-src-attr 'unsafe-inline'");
        policy.Should().NotContain("style-src-elem");
    }

    [Fact]
    public void WithStyleNonce_PutsTheResponseNonceInThePolicy()
    {
        var policy = ContentSecurityPolicy.BuildPolicy([], [], []);

        var perRequest = ContentSecurityPolicy.WithStyleNonce(policy, "abc123==");

        Directive(perRequest, "style-src").Should().Be("style-src 'self' 'nonce-abc123=='");
        perRequest.Should().NotContain(ContentSecurityPolicy.StyleNoncePlaceholder);
    }

    [Fact]
    public void RenderIndex_PutsTheSameNonceInTheShell()
    {
        const string template =
            "<head><meta name=\"csp-nonce\" nonce=\"__CSP_STYLE_NONCE__\" /></head>";

        ContentSecurityPolicy.RenderIndex(template, "abc123==")
            .Should().Be("<head><meta name=\"csp-nonce\" nonce=\"abc123==\" /></head>");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void WithStyleNonce_RefusesAnEmptyNonce(string? nonce)
    {
        var act = () => ContentSecurityPolicy.WithStyleNonce("style-src 'self'", nonce!);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Policy_NeverRelaxesScripts()
    {
        // The inline bootstrap was moved to /runtime-config.js precisely so this can stay
        // strict. Script injection is the risk that matters; style injection is not the same.
        var policy = ContentSecurityPolicy.BuildPolicy([], [], []);

        policy.Should().Contain("script-src 'self';");
        Directive(policy, "script-src").Should().NotContain("unsafe-inline");
        policy.Should().NotContain("unsafe-eval");
    }

    [Fact]
    public void Policy_KeepsTheFramingAndBaseUriHardening()
    {
        var policy = ContentSecurityPolicy.BuildPolicy([], [], []);

        policy.Should().Contain("frame-ancestors 'none';");
        policy.Should().Contain("base-uri 'self';");
    }

    // ---------- Origin normalisation ----------

    [Theory]
    [InlineData("https://iam.example.com", "https://iam.example.com")]
    [InlineData("https://iam.example.com/", "https://iam.example.com")]
    [InlineData("https://iam.example.com/auth/callback", "https://iam.example.com")]
    [InlineData("  https://iam.example.com  ", "https://iam.example.com")]
    [InlineData("http://localhost:5000", "http://localhost:5000")]
    public void ToOrigin_ReducesAUrlToItsOrigin(string value, string expected) =>
        ContentSecurityPolicy.ToOrigin(value).Should().Be(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("__BLOCKS_IAM_BASE_URL__")]   // an unreplaced placeholder
    [InlineData("not a url")]
    [InlineData("javascript:alert(1)")]
    [InlineData("'unsafe-inline'")]
    public void ToOrigin_DropsAnythingThatIsNotAnHttpOrigin(string? value)
    {
        // A malformed or hostile secret must not be able to append a source expression -- or
        // a whole directive -- to the policy.
        ContentSecurityPolicy.ToOrigin(value).Should().BeNull();
    }

    [Fact]
    public void Build_DeduplicatesOriginsThatSeveralKeysShare()
    {
        // BLOCKS_OS_BASE_URL and BLOCKS_OS_URL routinely name the same host.
        var policy = ContentSecurityPolicy.Build(Config(new()
        {
            ["FrontendRuntime:BLOCKS_OS_BASE_URL"] = "https://os.example.com",
            ["FrontendRuntime:BLOCKS_OS_URL"] = "https://os.example.com/",
        }));

        Occurrences(Directive(policy, "connect-src"), "https://os.example.com").Should().Be(1);
    }

    // ---------- The shipped configuration ----------

    [Fact]
    public void ShippedAppSettings_ParseAndCarryTheNonDerivableOrigins()
    {
        // appsettings.json is JSON-with-comments; this also proves the config provider accepts
        // it, which no other test would catch before startup.
        var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        if (!File.Exists(path)) return;

        var configuration = new ConfigurationBuilder().AddJsonFile(path).Build();
        var policy = ContentSecurityPolicy.Build(configuration);

        // The extra origins moved from appsettings.json to per-environment secrets, so the
        // shipped file may carry none. Whatever it does carry must reach the policy.
        policy.Should().Contain("default-src 'self';");
        foreach (var origin in ContentSecurityPolicy.Split(configuration["Csp:ExtraConnectSrc"]))
            Directive(policy, "connect-src").Should().Contain(origin!);
        foreach (var origin in ContentSecurityPolicy.Split(configuration["Csp:ExtraImgSrc"]))
            Directive(policy, "img-src").Should().Contain(origin!);
    }

    /// <summary>
    /// The data console's file previews (PDF iframe, video and audio players) load the pre-signed storage URL itself,
    /// and frame-src/media-src carry no blob:. Only the base and dev files carry the dev storage host; stg and prod
    /// must not inherit it, so devops sets the real storage origin there (switch-over blocker in the handoff).
    /// </summary>
    [Theory]
    [InlineData("dev", true)]
    [InlineData("stg", false)]
    [InlineData("prod", false)]
    public void Api_appsettings_carry_the_dev_storage_host_only_in_base_and_dev(string environment, bool carriesDevHost)
    {
        const string devHost = "https://blocksdev.blob.core.windows.net";
        var api = Path.Combine(RepoPaths.ApiProject);
        var merged = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(api, "appsettings.json"))
            .AddJsonFile(Path.Combine(api, $"appsettings.{environment}.json"))
            .Build();
        var policy = ContentSecurityPolicy.Build(merged);

        foreach (var directiveName in new[] { "frame-src", "media-src" })
        {
            var directive = Directive(policy, directiveName);
            if (carriesDevHost) directive.Should().Contain(devHost);
            else directive.Should().NotContain("blocksdev");
            directive.Should().NotContain("blob:");
        }
    }

    [Fact]
    public void Base_appsettings_carry_the_dev_storage_host_for_previews()
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(RepoPaths.ApiProject, "appsettings.json")).Build();
        var policy = ContentSecurityPolicy.Build(configuration);

        Directive(policy, "frame-src").Should().Contain("https://blocksdev.blob.core.windows.net");
        Directive(policy, "media-src").Should().Contain("https://blocksdev.blob.core.windows.net");
    }

    private static string Directive(string policy, string name) =>
        policy
            .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Single(part => part.Split(' ')[0] == name);

    private static int Occurrences(string haystack, string needle)
    {
        var count = 0;
        for (var i = haystack.IndexOf(needle, StringComparison.Ordinal); i >= 0;
             i = haystack.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
        {
            count++;
        }
        return count;
    }
}
