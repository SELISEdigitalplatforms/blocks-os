using Blocks.TestSupport;
using FluentAssertions;
using Localization.DomainService.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Xunit;
using static Localization.DomainService.Tests.Services.Assistant.BlocksAgents.BlocksAgentsFixture;
using ManualTimeProvider = Localization.DomainService.Tests.Shared.ManualTimeProvider;

namespace Localization.DomainService.Tests.Services.Assistant.BlocksAgents
{
    /// <summary>
    /// Spec #374 §6.4 and §6.5: every resolution cause in step order (no I/O for steps 1 and 2), the catalogue tenant
    /// default, the ApiVersion table, the URL rules and provider mapping (ported from Blocks Studio), the 5-minute cache
    /// with counted reads (P1, P2), single flight, expiry and sweep (H7, C2, C16), the 5 s timeout (C4, P3) and the
    /// once-per-period warning without key or ids beyond project and model (C2, C13).
    /// </summary>
    public class TranslationModelResolverTests
    {
        private readonly CountingCatalog _catalog = new();
        private readonly CountingKeyStore _keys = new();
        private readonly RecordingLogger<TranslationModelResolver> _logger = new();
        private readonly ManualTimeProvider _clock = new();

        private TranslationModelResolver Resolver(IConfiguration? settings = null, TimeProvider? clock = null) =>
            new(settings ?? Settings(), _catalog, _keys, _logger, clock ?? _clock);

        private List<string> Warnings => _logger.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message).ToList();

        // ---- success: URL, header, key (H1, H3, Ex 1 to Ex 3) ----

        [Fact]
        public async Task An_azure_entry_resolves_to_the_deployment_url_with_the_api_key_header()
        {
            var result = await Resolver().ResolveAsync("project-p");

            result.Succeeded.Should().BeTrue();
            result.ModelId.Should().Be(ModelId);
            result.Provider.Should().Be("azure");
            result.ModelName.Should().Be(ModelName);
            result.ChatCompletionsUrl.Should().Be(AzureUrl);
            result.EndpointHost.Should().Be("x.openai.azure.com");
            result.AuthHeader.Should().Be(ModelAuthHeader.ApiKey);
            result.Key.Should().Be(ApiKeyValue);
            _catalog.Requests.Should().Equal((CatalogTenant, ModelId));
            _keys.Requests.Should().Equal((ModelId, "project-p", CatalogTenant, ""));
            Warnings.Should().BeEmpty();
        }

        [Theory]
        [InlineData("azure", "https://x.openai.azure.com/", "https://x.openai.azure.com/openai/deployments/gpt-4o-mini/chat/completions?api-version=2024-12-01-preview")]
        [InlineData("azure", "https://x.openai.azure.com", "https://x.openai.azure.com/openai/deployments/gpt-4o-mini/chat/completions?api-version=2024-12-01-preview")]
        [InlineData("azure", "https://x.openai.azure.com/openai", "https://x.openai.azure.com/openai/deployments/gpt-4o-mini/chat/completions?api-version=2024-12-01-preview")]
        [InlineData("azure", "https://x.openai.azure.com/OpenAI/", "https://x.openai.azure.com/OpenAI/deployments/gpt-4o-mini/chat/completions?api-version=2024-12-01-preview")]
        [InlineData("azure", "https://x.openai.azure.com/openai/deployments/mini-prod", "https://x.openai.azure.com/openai/deployments/mini-prod/chat/completions?api-version=2024-12-01-preview")]
        [InlineData("azure", "https://r.cognitiveservices.azure.com/openai/", "https://r.cognitiveservices.azure.com/openai/deployments/gpt-4o-mini/chat/completions?api-version=2024-12-01-preview")]
        [InlineData("openai", "https://api.openai.com/v1/", "https://api.openai.com/v1/chat/completions")]
        [InlineData("openai", "https://api.openai.com/v1", "https://api.openai.com/v1/chat/completions")]
        public void Url_rules_of_Ex_1_to_Ex_3(string provider, string apiBase, string expected)
        {
            TranslationModelResolver.ChatCompletionsUrl(provider, apiBase, ModelName, ApiVersion).AbsoluteUri.Should().Be(expected);
        }

        [Fact]
        public void The_model_name_is_escaped_in_the_deployment_path()
        {
            TranslationModelResolver.ChatCompletionsUrl("azure", "https://x.openai.azure.com", "my model/1", ApiVersion).AbsoluteUri
                .Should().Be("https://x.openai.azure.com/openai/deployments/my%20model%2F1/chat/completions?api-version=2024-12-01-preview");
        }

        [Theory]
        [InlineData("azure", ModelAuthHeader.ApiKey)]
        [InlineData("Azure", ModelAuthHeader.ApiKey)]
        [InlineData(" AZURE ", ModelAuthHeader.ApiKey)]
        [InlineData("openai", ModelAuthHeader.Bearer)]
        [InlineData("OpenAI", ModelAuthHeader.Bearer)]
        public async Task Provider_maps_onto_its_auth_header(string provider, ModelAuthHeader expected)
        {
            _catalog.Entry = Entry(provider: provider);

            var result = await Resolver().ResolveAsync("p");

            result.Succeeded.Should().BeTrue();
            result.Provider.Should().Be(provider.Trim().ToLowerInvariant());
            result.AuthHeader.Should().Be(expected);
        }

        [Fact]
        public async Task An_openai_entry_ignores_the_api_version()
        {
            _catalog.Entry = Entry(provider: "openai", apiBase: "https://api.openai.com/v1/", apiVersion: null);

            var result = await Resolver().ResolveAsync("p");

            result.Succeeded.Should().BeTrue();
            result.ChatCompletionsUrl.Should().Be("https://api.openai.com/v1/chat/completions");
            result.AuthHeader.Should().Be(ModelAuthHeader.Bearer);
        }

        // ---- ApiVersion (H12, C3, Ex 4) ----

        [Theory]
        [InlineData("2024-08-01-preview", true)]
        [InlineData("2024-10-21", true)]
        [InlineData("2024-12-01-preview", true)]
        [InlineData(" 2024-12-01-PREVIEW ", true)]
        [InlineData("2025-04-01-preview", true)]
        [InlineData(null, false)]
        [InlineData("", false)]
        [InlineData("latest", false)]
        [InlineData("2024-07-01-preview", false)]
        [InlineData("2024-06-01", false)]
        [InlineData("2024-8-1", false)]
        [InlineData("2024-08-01-beta", false)]
        public void ApiVersion_table(string? apiVersion, bool supported)
        {
            TranslationModelResolver.IsSupportedApiVersion(apiVersion).Should().Be(supported);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("latest")]
        [InlineData("2024-07-01-preview")]
        [InlineData("2024-06-01")]
        [InlineData("2024-8-1")]
        public async Task C3_an_azure_entry_with_an_unsupported_api_version_fails_with_api_version(string? apiVersion)
        {
            _catalog.Entry = Entry(apiVersion: apiVersion);

            var result = await Resolver().ResolveAsync("p");

            result.Cause.Should().Be(TranslationModelCauses.ApiVersion);
            _keys.Reads.Should().Be(0);
        }

        // ---- causes in step order (C8, C9) ----

        [Fact]
        public async Task C8_no_default_model_id_fails_without_any_read()
        {
            var result = await Resolver(Settings(defaultModelId: null)).ResolveAsync("p");

            result.Cause.Should().Be(TranslationModelCauses.NoDefaultModel);
            result.ModelId.Should().BeNull();
            _catalog.Reads.Should().Be(0);
            _keys.Reads.Should().Be(0);
            Warnings.Should().ContainSingle().Which.Should().Be(
                "Localization AI: Blocks Agents model not resolved for project p (no_default_model, model none); this project uses the Azure fallback for 5 minutes");
        }

        [Fact]
        public async Task C8_a_default_model_outside_the_allowed_list_fails_without_any_read()
        {
            var result = await Resolver(Settings(allowed: new[] { "other-model" })).ResolveAsync("p");

            result.Cause.Should().Be(TranslationModelCauses.ModelNotAllowed);
            _catalog.Reads.Should().Be(0);
            _keys.Reads.Should().Be(0);
        }

        [Fact]
        public async Task The_allowed_list_is_trimmed_ignores_empty_entries_and_compares_ordinally()
        {
            (await Resolver(Settings(allowed: new[] { "", "  " + ModelId + " " })).ResolveAsync("p")).Succeeded.Should().BeTrue();
            (await Resolver(Settings(allowed: new[] { ModelId.ToUpperInvariant() })).ResolveAsync("q")).Cause.Should().Be(TranslationModelCauses.ModelNotAllowed);
        }

        [Fact]
        public async Task C8_no_catalogue_tenant_and_no_frontend_key_fails_with_no_catalog_tenant()
        {
            var result = await Resolver(Settings(catalogTenant: null)).ResolveAsync("p");

            result.Cause.Should().Be(TranslationModelCauses.NoCatalogTenant);
            _catalog.Reads.Should().Be(0);
        }

        [Fact]
        public async Task H6_without_CatalogTenantId_the_frontend_key_is_the_catalogue_tenant()
        {
            var result = await Resolver(Settings(catalogTenant: null, frontendKey: " frontend-tenant ")).ResolveAsync("p");

            result.Succeeded.Should().BeTrue();
            _catalog.Requests.Should().Equal(("frontend-tenant", ModelId));
            _keys.Requests.Single().CatalogTenant.Should().Be("frontend-tenant");
        }

        [Fact]
        public async Task H6_CatalogTenantId_wins_over_the_frontend_key_for_the_catalogue_and_the_key_record()
        {
            var result = await Resolver(Settings(frontendKey: "frontend-tenant")).ResolveAsync("p");

            result.Succeeded.Should().BeTrue();
            _catalog.Requests.Should().Equal((CatalogTenant, ModelId));
            _keys.Requests.Single().CatalogTenant.Should().Be(CatalogTenant);
        }

        [Fact]
        public async Task C9_no_catalogue_entry_fails_with_no_catalog_entry()
        {
            _catalog.Entry = null;

            (await Resolver().ResolveAsync("p")).Cause.Should().Be(TranslationModelCauses.NoCatalogEntry);
            _keys.Reads.Should().Be(0);
        }

        [Theory]
        [InlineData("https://x.openai.azure.com/", "")]
        [InlineData("https://x.openai.azure.com/", "  ")]
        [InlineData("not a url", ModelName)]
        [InlineData("/relative/path", ModelName)]
        [InlineData("ftp://x.openai.azure.com/", ModelName)]
        [InlineData("", ModelName)]
        public async Task C9_an_unusable_entry_fails_with_catalog_entry_invalid(string apiBase, string modelName)
        {
            _catalog.Entry = Entry(apiBase: apiBase, modelName: modelName);

            (await Resolver().ResolveAsync("p")).Cause.Should().Be(TranslationModelCauses.CatalogEntryInvalid);
            _keys.Reads.Should().Be(0);
        }

        [Theory]
        [InlineData("anthropic")]
        [InlineData("some-other-provider")]
        [InlineData("")]
        public async Task C9_a_provider_other_than_azure_or_openai_fails_with_unsupported_provider(string provider)
        {
            _catalog.Entry = Entry(provider: provider);

            (await Resolver().ResolveAsync("p")).Cause.Should().Be(TranslationModelCauses.UnsupportedProvider);
            _keys.Reads.Should().Be(0);
        }

        [Theory]
        [InlineData(TranslationModelCauses.NoKey)]
        [InlineData(TranslationModelCauses.KeyRecordUnusable)]
        public async Task A_key_lookup_failure_is_the_resolution_cause(string cause)
        {
            _keys.Answer = _ => ModelKeyLookup.Failed(cause);

            (await Resolver().ResolveAsync("p")).Cause.Should().Be(cause);
        }

        [Fact]
        public async Task The_decoded_inline_key_is_passed_to_the_key_lookup()
        {
            _catalog.Entry = Entry(inlineKey: "inline-key");

            await Resolver().ResolveAsync("p");

            _keys.Requests.Single().InlineKey.Should().Be("inline-key");
        }

        [Theory]
        [InlineData("catalogue")]
        [InlineData("keys")]
        public async Task C7_a_store_or_vault_exception_is_store_unreachable_with_the_type_only(string failing)
        {
            var error = new MongoException("mongodb://user:secret@db-host/SecretStore " + ApiKeyValue);
            if (failing == "catalogue") _catalog.Throw = error; else _keys.Throw = error;

            var result = await Resolver().ResolveAsync("p");

            result.Cause.Should().Be(TranslationModelCauses.StoreUnreachable);
            result.ExceptionType.Should().Be(nameof(MongoException));
            Warnings.Should().ContainSingle().Which.Should().Be(
                $"Localization AI: Blocks Agents model not resolved for project p (store_unreachable, model {ModelId}: MongoException); this project uses the Azure fallback for 5 minutes");
            _logger.Entries.Should().OnlyContain(e => e.Exception == null);
            string.Join("\n", _logger.Entries.Select(e => e.Message)).Should().NotContain("secret").And.NotContain(ApiKeyValue).And.NotContain("db-host");
        }

        // ---- cache, single flight, expiry, sweep (H7, H9, C2, C16, P1, P2) ----

        [Fact]
        public async Task H7_P1_a_success_is_reused_for_5_minutes_with_no_further_read()
        {
            var resolver = Resolver();

            var first = await resolver.ResolveAsync("p");
            _clock.Advance(TimeSpan.FromMinutes(4));
            var again = await resolver.ResolveAsync("p");

            again.Should().BeSameAs(first);
            _catalog.Reads.Should().Be(1);
            _keys.Reads.Should().Be(1);
        }

        [Fact]
        public async Task H7_P1_a_failure_is_reused_for_5_minutes_too_and_warns_once()
        {
            _catalog.Entry = null;
            var resolver = Resolver();

            for (var i = 0; i < 5; i++)
            {
                (await resolver.ResolveAsync("p")).Cause.Should().Be(TranslationModelCauses.NoCatalogEntry);
                _clock.Advance(TimeSpan.FromSeconds(30));
            }

            _catalog.Reads.Should().Be(1);
            Warnings.Should().ContainSingle();
        }

        [Fact]
        public async Task C2_after_expiry_a_repeated_failure_warns_again_and_fixed_data_is_picked_up()
        {
            _catalog.Entry = null;
            var resolver = Resolver();

            await resolver.ResolveAsync("p");
            _clock.Advance(TimeSpan.FromMinutes(5));
            await resolver.ResolveAsync("p");
            Warnings.Should().HaveCount(2);

            _catalog.Entry = Entry();
            _clock.Advance(TimeSpan.FromMinutes(5));
            var fixedResult = await resolver.ResolveAsync("p");

            fixedResult.Succeeded.Should().BeTrue();
            _catalog.Reads.Should().Be(3);
            Warnings.Should().HaveCount(2);
        }

        [Fact]
        public async Task C2_fixed_configuration_is_picked_up_after_expiry()
        {
            var settings = Settings(defaultModelId: null);
            var resolver = Resolver(settings);
            (await resolver.ResolveAsync("p")).Cause.Should().Be(TranslationModelCauses.NoDefaultModel);

            settings[LocalizationAiSettings.DefaultModelIdKey] = ModelId;
            (await resolver.ResolveAsync("p")).Cause.Should().Be(TranslationModelCauses.NoDefaultModel, "the failure is cached");
            _clock.Advance(TimeSpan.FromMinutes(5));

            (await resolver.ResolveAsync("p")).Succeeded.Should().BeTrue();
        }

        [Fact]
        public async Task H7_P1_concurrent_first_calls_of_one_project_share_one_resolution()
        {
            _catalog.Release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resolver = Resolver();

            var calls = Enumerable.Range(0, 10).Select(_ => resolver.ResolveAsync("p")).ToList();
            _catalog.Release.SetResult();
            var results = await Task.WhenAll(calls);

            results.Should().OnlyContain(r => ReferenceEquals(r, results[0]) && r.Succeeded);
            _catalog.Reads.Should().Be(1);
            _keys.Reads.Should().Be(1);
        }

        [Fact]
        public async Task H9_each_project_has_its_own_entry_and_key_record()
        {
            _keys.Answer = project => ModelKeyLookup.Found("key-of-" + project);
            var resolver = Resolver();

            var results = await Task.WhenAll(resolver.ResolveAsync("project-a"), resolver.ResolveAsync("project-b"), resolver.ResolveAsync("project-a"));

            results[0].Key.Should().Be("key-of-project-a");
            results[1].Key.Should().Be("key-of-project-b");
            results[2].Should().BeSameAs(results[0]);
            _catalog.Reads.Should().Be(2);
            _keys.Requests.Select(r => r.ProjectId).Should().BeEquivalentTo(new[] { "project-a", "project-b" });
        }

        [Fact]
        public async Task A11_an_empty_project_id_is_cached_under_the_empty_string()
        {
            var resolver = Resolver();

            await resolver.ResolveAsync("");
            await resolver.ResolveAsync(null!);

            _catalog.Reads.Should().Be(1);
            _keys.Requests.Single().ProjectId.Should().BeEmpty();
        }

        [Fact]
        public async Task C16_P6_expired_entries_are_removed_at_the_next_lookup_of_any_project()
        {
            var resolver = Resolver();
            await resolver.ResolveAsync("a");
            await resolver.ResolveAsync("b");
            resolver.CachedProjectCount.Should().Be(2);

            _clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
            await resolver.ResolveAsync("c");

            resolver.CachedProjectCount.Should().Be(1);
        }

        // ---- timeout (C4, P3, Ex 7) ----

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task C4_a_resolution_slower_than_5_s_fails_with_timeout_and_is_cached(bool ignoresCancellation)
        {
            _catalog.Release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _catalog.IgnoreCancellation = ignoresCancellation;
            var resolver = Resolver();

            var pending = resolver.ResolveAsync("p");
            pending.IsCompleted.Should().BeFalse();
            _clock.Advance(TimeSpan.FromSeconds(5));
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(10));

            result.Cause.Should().Be(TranslationModelCauses.Timeout);
            Warnings.Should().ContainSingle().Which.Should().Be(
                $"Localization AI: Blocks Agents model not resolved for project p (timeout, model {ModelId}: TimeoutException); this project uses the Azure fallback for 5 minutes");

            // A late finish of the abandoned lookup changes nothing.
            _catalog.Release.SetResult();
            _clock.Advance(TimeSpan.FromSeconds(1));
            (await resolver.ResolveAsync("p")).Should().BeSameAs(result);
            _catalog.Reads.Should().Be(1);
            Warnings.Should().ContainSingle();
        }

        [Fact]
        public async Task C4_a_resolution_under_5_s_is_not_cut_off()
        {
            _catalog.Release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resolver = Resolver();

            var pending = resolver.ResolveAsync("p");
            _clock.Advance(TimeSpan.FromSeconds(4.9));
            _catalog.Release.SetResult();

            (await pending.WaitAsync(TimeSpan.FromSeconds(10))).Succeeded.Should().BeTrue();
        }

        [Fact]
        public async Task The_cache_expiry_counts_from_when_the_result_was_produced()
        {
            _catalog.Release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resolver = Resolver();
            var pending = resolver.ResolveAsync("p");
            _clock.Advance(TimeSpan.FromSeconds(3));
            _catalog.Release.SetResult();
            await pending.WaitAsync(TimeSpan.FromSeconds(10));
            _catalog.Release = null;

            _clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
            await resolver.ResolveAsync("p");

            _catalog.Reads.Should().Be(1, "5 minutes have not passed since the result was produced");
        }

        // ---- C13: logs ----

        [Fact]
        public async Task C13_no_log_line_carries_the_key_the_api_base_or_the_inline_key()
        {
            _catalog.Entry = Entry(provider: "anthropic", inlineKey: "inline-secret");
            var resolver = Resolver();

            await resolver.ResolveAsync("p");

            var text = string.Join("\n", _logger.Entries.Select(e => e.Message));
            text.Should().NotContain(ApiKeyValue).And.NotContain("x.openai.azure.com").And.NotContain("inline-secret").And.NotContain(CatalogTenant);
        }

        [Fact]
        public void The_resolution_never_renders_its_key()
        {
            var resolution = TranslationModelResolution.Success(ModelId, "azure", ModelName, new Uri(AzureUrl), ModelAuthHeader.ApiKey, ApiKeyValue);

            resolution.ToString().Should().NotContain(ApiKeyValue);
            ModelKeyLookup.Found(ApiKeyValue).ToString().Should().NotContain(ApiKeyValue);
        }
    }
}
