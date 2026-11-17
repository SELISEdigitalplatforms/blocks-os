using Api.Composition;
using Blocks.Hosting.Web;
using FluentAssertions;

namespace Api.Tests.Data;

/// <summary>
/// The Api fills <c>__KEY__</c> placeholders in the published <c>runtime-config.js</c>. A key the rewriter knows but the
/// shipped file does not carry as a placeholder is never filled, and the console reads an empty value. This reads the REAL
/// <c>client/public/runtime-config.js</c>.
/// </summary>
public sealed class RuntimeConfigTemplateTests
{
    /// <summary>Keys the file sets from <c>window.location</c> on purpose: the console is served from its own origin.</summary>
    private static readonly string[] SelfOrigin = ["BLOCKS_OS_BASE_URL", "BLOCKS_OS_CALLBACK_URL"];

    /// <summary>
    /// Keys the rewriter knows (from the old Apis) that the console does not read today; checked below, so an exemption
    /// cannot hide a key the console starts to read (the area that does adds its placeholder).
    /// </summary>
    private static readonly string[] NotReadByTheConsole =
        ["BLOCKS_API_BASE_URL", "BLOCKS_APP_URL", "BLOCKS_IDP_BASE_URL", "BLOCKS_OS_URL", "BLOCKS_PUBLIC_API_BASE_URL"];

    private static string Template() =>
        File.ReadAllText(Path.Combine(RepoPaths.Server, "..", "client", "public", "runtime-config.js"));

    [Fact]
    public void Every_frontend_runtime_key_is_a_placeholder_in_the_shipped_runtime_config()
    {
        var template = Template();

        var missing = RuntimeConfigRewriter.FrontendRuntimeKeys
            .Where(key => !SelfOrigin.Contains(key) && !NotReadByTheConsole.Contains(key))
            .Where(key => !template.Contains($"{key}: \"__{key}__\"", StringComparison.Ordinal))
            .ToList();

        missing.Should().BeEmpty("the Api can only fill a key the shipped runtime-config.js carries as __KEY__");
    }

    [Fact]
    public void Every_computed_token_is_a_placeholder_in_the_shipped_runtime_config()
    {
        var template = Template();

        foreach (var token in ApiStartup.ComputedRuntimeTokens.Keys)
        {
            var key = token.Trim('_');
            template.Should().Contain($"{key}: \"{token}\"", $"computed token {token}");
        }
    }

    [Fact]
    public void Exempt_keys_are_really_not_read_by_the_console()
    {
        var client = Path.Combine(RepoPaths.Server, "..", "client", "app");
        var sources = Directory.EnumerateFiles(client, "*.ts*", SearchOption.AllDirectories)
            .Where(f => !f.Contains(".test.", StringComparison.Ordinal))
            .Select(File.ReadAllText)
            .ToList();

        foreach (var key in NotReadByTheConsole)
        {
            sources.Should().NotContain(text => text.Contains(key, StringComparison.Ordinal), $"{key} is exempt because nothing reads it");
        }
    }
}
