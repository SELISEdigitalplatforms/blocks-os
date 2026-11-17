using Blocks.Hosting.Web;
using FluentAssertions;
using Microsoft.Extensions.Configuration;

namespace Shared.Tests.Hosting;

public sealed class RuntimeConfigRewriterTests : IDisposable
{
    private readonly string _wwwroot = Path.Combine(Path.GetTempPath(), "rcr_" + Guid.NewGuid().ToString("N"));

    public RuntimeConfigRewriterTests() => Directory.CreateDirectory(Path.Combine(_wwwroot, "monaco"));

    public void Dispose() => Directory.Delete(_wwwroot, recursive: true);

    private static IConfiguration Config(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static readonly IReadOnlyDictionary<string, Func<IConfiguration, string?>> NoComputed =
        new Dictionary<string, Func<IConfiguration, string?>>();

    [Fact]
    public async Task Fills_tokens_of_all_five_consoles_from_FrontendRuntime()
    {
        var file = Path.Combine(_wwwroot, "runtime-config.js");
        await File.WriteAllTextAsync(file,
            "a=\"__BLOCKS_OS_CLIENT_ID__\";b=\"__BLOCKS_PUBLIC_API_BASE_URL__\";c=\"__BLOCKS_DATA_IMPORT_SAMPLE_FILE__\";d=\"__BLOCKS_GRAPHQL_PUBLIC_URL__\";e=\"__BLOCKS_CNAME_BASE_URL__\"");

        await RuntimeConfigRewriter.RewriteRuntimeConfigAsync(_wwwroot, Config(new()
        {
            ["FrontendRuntime:BLOCKS_OS_CLIENT_ID"] = "os-client",
            ["FrontendRuntime:BLOCKS_PUBLIC_API_BASE_URL"] = "https://public.test",
            ["FrontendRuntime:BLOCKS_DATA_IMPORT_SAMPLE_FILE"] = "sample.csv",
            ["FrontendRuntime:BLOCKS_GRAPHQL_PUBLIC_URL"] = "https://gql.test",
            ["FrontendRuntime:BLOCKS_CNAME_BASE_URL"] = "cname.test",
        }), NoComputed);

        (await File.ReadAllTextAsync(file)).Should().Be(
            "a=\"os-client\";b=\"https://public.test\";c=\"sample.csv\";d=\"https://gql.test\";e=\"cname.test\"");
    }

    [Fact]
    public async Task Computed_tokens_are_filled_and_blank_values_leave_the_token()
    {
        var file = Path.Combine(_wwwroot, "index.html");
        await File.WriteAllTextAsync(file, "__BLOCKS_GRAPHQL_DEPRECATED_SINCE__|__BLOCKS_IAM_CLIENT_ID__|__BLOCKS_NOT_A_TOKEN__");

        await RuntimeConfigRewriter.RewriteRuntimeConfigAsync(
            _wwwroot,
            Config(new() { ["DataGateway:GraphQL:DeprecatedSince"] = " 2026-12-01 ", ["FrontendRuntime:BLOCKS_IAM_CLIENT_ID"] = "  " }),
            new Dictionary<string, Func<IConfiguration, string?>>
            {
                ["__BLOCKS_GRAPHQL_DEPRECATED_SINCE__"] = c => c["DataGateway:GraphQL:DeprecatedSince"]?.Trim(),
            });

        (await File.ReadAllTextAsync(file)).Should().Be("2026-12-01|__BLOCKS_IAM_CLIENT_ID__|__BLOCKS_NOT_A_TOKEN__");
    }

    [Fact]
    public async Task Only_text_assets_are_rewritten_and_monaco_is_skipped()
    {
        var png = Path.Combine(_wwwroot, "logo.png");
        var monaco = Path.Combine(_wwwroot, "monaco", "editor.js");
        var css = Path.Combine(_wwwroot, "app.css");
        await File.WriteAllTextAsync(png, "__BLOCKS_OS_CLIENT_ID__");
        await File.WriteAllTextAsync(monaco, "__BLOCKS_OS_CLIENT_ID__");
        await File.WriteAllTextAsync(css, "__BLOCKS_OS_CLIENT_ID__");

        await RuntimeConfigRewriter.RewriteRuntimeConfigAsync(
            _wwwroot, Config(new() { ["FrontendRuntime:BLOCKS_OS_CLIENT_ID"] = "x" }), NoComputed);

        (await File.ReadAllTextAsync(png)).Should().Be("__BLOCKS_OS_CLIENT_ID__");
        (await File.ReadAllTextAsync(monaco)).Should().Be("__BLOCKS_OS_CLIENT_ID__");
        (await File.ReadAllTextAsync(css)).Should().Be("x");
    }

    [Fact]
    public void Token_list_is_the_union_of_the_five_consoles()
    {
        RuntimeConfigRewriter.FrontendRuntimeKeys.Should().HaveCount(47)
            .And.OnlyHaveUniqueItems()
            .And.Contain(["BLOCKS_PUBLIC_API_BASE_URL", "BLOCKS_DATA_IMPORT_SAMPLE_FILE", "BLOCKS_GRAPHQL_PUBLIC_URL", "BLOCKS_ALLOWED_SERVICES"])
            .And.NotContain("BLOCKS_GRAPHQL_DEPRECATED_SINCE");
    }
}
