using System.Net;
using System.Security.Cryptography;
using FluentAssertions;
using Localization.DomainService.Repositories;
using Localization.DomainService.Services;
using Localization.DomainService.Shared.Entities;
using Localization.DomainService.Tests.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;
using static Localization.DomainService.Tests.Services.Assistant.BlocksAgents.BlocksAgentsFixture;

namespace Localization.DomainService.Tests.Services.Assistant.BlocksAgents
{
    /// <summary>
    /// Spec #374 §6.6 end to end through <see cref="AssistantService"/> over a recording HTTP handler: the Provider switch
    /// (H11, C17), the test seam (C15), the fallback per cause through <c>SuggestTranslation</c> and
    /// <c>SuggestTranslations</c> (C1), no Azure retry after a resolved failure (C11), the shared throttle pause and gate
    /// (C12), two projects at once (H9), one resolution per suggestion, batch run and job scope, also across an expired
    /// cache (H8, A5, P2, P4), and one Information line per request on both paths (H10, C13).
    /// </summary>
    public class AssistantServiceBlocksAgentsTests
    {
        private const string Project = "project-374";
        private const string BlocksAgentsAnswer = "Von Blocks Agents";
        private const string AzureAnswer = "Von Azure";
        private static readonly byte[] _salt = { 1, 2, 3, 4, 5, 6, 7, 8 };

        private readonly Blocks.TestSupport.RecordingLogger<AssistantService> _logger = new();
        private readonly RecordingHandler _http;
        private readonly StubResolver _resolver = new();

        public AssistantServiceBlocksAgentsTests()
        {
            TestBlocksContext.Set(Project);
            _http = new RecordingHandler(Reply);
        }

        public static IEnumerable<object[]> Causes() => new[]
        {
            TranslationModelCauses.NoDefaultModel, TranslationModelCauses.ModelNotAllowed, TranslationModelCauses.NoCatalogTenant,
            TranslationModelCauses.NoCatalogEntry, TranslationModelCauses.CatalogEntryInvalid, TranslationModelCauses.UnsupportedProvider,
            TranslationModelCauses.ApiVersion, TranslationModelCauses.NoKey, TranslationModelCauses.KeyRecordUnusable,
            TranslationModelCauses.StoreUnreachable, TranslationModelCauses.Timeout
        }.Select(cause => new object[] { cause });

        /// <summary>Answers by path: the fallback endpoint says <see cref="AzureAnswer"/>, any other host <see cref="BlocksAgentsAnswer"/>.</summary>
        private static HttpResponseMessage Reply(HttpRequestMessage request)
        {
            var body = JObject.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            var text = request.RequestUri!.AbsoluteUri == FallbackEndpoint ? AzureAnswer : BlocksAgentsAnswer;
            if (body["response_format"] == null)
                return Answer(text);

            var sources = BatchTranslationFakes.FencedBlocks(body["messages"]!.Last!["content"]!.Value<string>()!);
            return Answer(BatchTranslationFakes.Answer(sources.Select((source, index) => (index + 1, (object?)(text + " " + source)))));
        }

        private sealed class StubResolver : ITranslationModelResolver
        {
            private int _calls;

            public Func<string, TranslationModelResolution> Answer { get; set; } = _ => Resolved();
            public int Calls => Volatile.Read(ref _calls);
            public List<string> Projects { get; } = new();

            public Task<TranslationModelResolution> ResolveAsync(string projectId)
            {
                Interlocked.Increment(ref _calls);
                lock (Projects) Projects.Add(projectId);
                return Task.FromResult(Answer(projectId));
            }

            public void Forget(string projectId)
            {
                // The assistant never drops cached models; only a saved setting does.
            }
        }

        /// <summary>Records the retry and pause delays instead of waiting them out.</summary>
        private sealed class TestService : AssistantService
        {
            public TestService(ILogger<AssistantService> logger, IConfiguration configuration, HttpClient httpClient, ILocalizationSecret secret,
                IGlossaryMatcherCache? cache, TimeProvider? clock, IAssistantConcurrencyGate? gate, ITranslationModelResolver? resolver)
                : base(logger, configuration, httpClient, secret, new Mock<IGlossaryRepository>().Object, cache, clock, gate, resolver)
            {
            }

            public List<TimeSpan> Delays { get; } = new();

            protected override Task Delay(TimeSpan delay, CancellationToken cancellationToken)
            {
                lock (Delays) Delays.Add(delay);
                cancellationToken.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            }
        }

        /// <summary>Counts every slot taken, for the shared-gate check.</summary>
        private sealed class CountingGate : IAssistantConcurrencyGate
        {
            private readonly SemaphoreAssistantConcurrencyGate _inner = new();
            private int _entered;

            public int Entered => Volatile.Read(ref _entered);

            public ValueTask<IDisposable> EnterAsync(CancellationToken cancellationToken = default)
            {
                Interlocked.Increment(ref _entered);
                return _inner.EnterAsync(cancellationToken);
            }
        }

        private static TranslationModelResolution Resolved(string url = AzureUrl, string provider = "azure") =>
            TranslationModelResolution.Success(ModelId, provider, ModelName, new Uri(url),
                provider == "azure" ? ModelAuthHeader.ApiKey : ModelAuthHeader.Bearer, ApiKeyValue);

        private static ILocalizationSecret Secret()
        {
            var secret = new Mock<ILocalizationSecret>();
            secret.SetupGet(s => s.AzureAIEncryptionKey).Returns("dummy-encryption-key");
            secret.SetupGet(s => s.AzureOpenAIEncryptedSecret).Returns(Encrypt("azure-fallback-key", "dummy-encryption-key"));
            return secret.Object;
        }

        private static string Encrypt(string plainText, string key)
        {
            using var aes = Aes.Create();
            var kdf = new Rfc2898DeriveBytes(key, _salt);
            aes.Key = kdf.GetBytes(aes.KeySize / 8);
            aes.IV = kdf.GetBytes(aes.BlockSize / 8);
            using var encryptor = aes.CreateEncryptor(aes.Key, aes.IV);
            using var ms = new MemoryStream();
            using (var cs = new CryptoStream(ms, encryptor, CryptoStreamMode.Write))
            using (var sw = new StreamWriter(cs)) { sw.Write(plainText); }
            return Convert.ToBase64String(ms.ToArray());
        }

        private TestService Service(IConfiguration? settings = null, ITranslationModelResolver? resolver = null, bool noResolver = false,
            IAssistantConcurrencyGate? gate = null, IGlossaryMatcherCache? cache = null, TimeProvider? clock = null) =>
            new(_logger, settings ?? Settings(), new HttpClient(_http), Secret(), cache, clock, gate, noResolver ? null : resolver ?? _resolver);

        private static SuggestLanguageRequest Query(string source = "Save") => BatchTranslationFakes.Query(source, module: null);

        private List<string> CallLines => _logger.Entries
            .Where(e => e.Level == LogLevel.Information && e.Message.StartsWith("Localization AI call:", StringComparison.Ordinal))
            .Select(e => e.Message).ToList();

        private const string BlocksAgentsLine = "Localization AI call: path BlocksAgents, provider azure, model " + ModelId + " (" + ModelName + "), host x.openai.azure.com";

        // ---- H1, H10: the Blocks Agents path ----

        [Fact]
        public async Task H1_H10_a_resolved_suggestion_goes_to_the_catalogue_endpoint_with_the_key_and_logs_one_line()
        {
            var result = await Service().SuggestTranslation(Query());

            result.Content.Should().Be(BlocksAgentsAnswer);
            var (request, body) = _http.Requests.Single();
            request.RequestUri!.AbsoluteUri.Should().Be(AzureUrl);
            request.Headers.GetValues("api-key").Should().Equal(ApiKeyValue);
            JObject.Parse(body)["model"]!.Value<string>().Should().Be(ModelName);
            JObject.Parse(body).ContainsKey("response_format").Should().BeFalse();
            CallLines.Should().Equal(BlocksAgentsLine);
            _resolver.Projects.Should().Equal(Project);
        }

        [Fact]
        public async Task H3_an_openai_model_is_called_with_a_bearer_token()
        {
            _resolver.Answer = _ => Resolved("https://api.openai.com/v1/chat/completions", "openai");

            (await Service().SuggestTranslation(Query())).Content.Should().Be(BlocksAgentsAnswer);

            var request = _http.Requests.Single().Request;
            request.Headers.Authorization!.ToString().Should().Be("Bearer " + ApiKeyValue);
            request.Headers.Contains("api-key").Should().BeFalse();
        }

        // ---- C1: fallback per cause ----

        [Theory]
        [MemberData(nameof(Causes))]
        public async Task C1_each_resolution_failure_uses_the_azure_client_for_the_suggestion(string cause)
        {
            _resolver.Answer = _ => TranslationModelResolution.Failure(cause, ModelId);

            var result = await Service().SuggestTranslation(Query());

            result.Content.Should().Be(AzureAnswer);
            _http.Urls.Should().Equal(FallbackEndpoint);
            _http.Requests.Single().Request.Headers.GetValues("api-key").Should().Equal("azure-fallback-key");
            CallLines.Should().Equal($"Localization AI call: path AzureFallback ({cause})");
        }

        [Theory]
        [MemberData(nameof(Causes))]
        public async Task C1_each_resolution_failure_uses_the_azure_client_for_a_batch_run(string cause)
        {
            _resolver.Answer = _ => TranslationModelResolution.Failure(cause, ModelId);

            var result = await Service().SuggestTranslations(new[] { Query("One"), Query("Two") });

            result.Results.Select(r => r.Content).Should().Equal(AzureAnswer, AzureAnswer);
            _http.Urls.Should().OnlyContain(url => url == FallbackEndpoint).And.HaveCount(2);
            _resolver.Calls.Should().Be(1, "one resolution for the batch run (A5)");
        }

        // ---- H11, C17, C15: the switch and the test seam ----

        [Theory]
        [InlineData("Azure")]
        [InlineData("azure")]
        [InlineData(null)]
        [InlineData("")]
        public async Task H11_with_Provider_Azure_or_absent_nothing_changes(string? provider)
        {
            var service = Service(Settings(provider: provider));

            (await service.SuggestTranslation(Query())).Content.Should().Be(AzureAnswer);
            await using (await service.BeginModelScopeAsync())
                (await service.SuggestTranslation(Query())).Content.Should().Be(AzureAnswer);

            _resolver.Calls.Should().Be(0);
            CallLines.Should().BeEmpty();
            _logger.Entries.Should().NotContain(e => e.Level == LogLevel.Warning);
            _http.Urls.Should().OnlyContain(url => url == FallbackEndpoint);
        }

        [Theory]
        [InlineData("blocksagents")]
        [InlineData(" BLOCKSAGENTS ")]
        public async Task A3_the_BlocksAgents_value_is_case_insensitive_and_trimmed(string provider)
        {
            (await Service(Settings(provider: provider)).SuggestTranslation(Query())).Content.Should().Be(BlocksAgentsAnswer);
        }

        [Fact]
        public async Task C17_an_unrecognised_Provider_means_the_azure_path_and_warns_once_when_built()
        {
            var service = Service(Settings(provider: "Gemini"));

            await service.SuggestTranslation(Query());
            await service.SuggestTranslation(Query());

            _resolver.Calls.Should().Be(0);
            _http.Urls.Should().OnlyContain(url => url == FallbackEndpoint);
            _logger.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message)
                .Should().Equal("Localization AI: unrecognised provider setting Gemini; every call uses the Azure path");
        }

        [Fact]
        public async Task C15_without_a_resolver_every_call_uses_the_azure_client_with_no_new_line()
        {
            (await Service(noResolver: true).SuggestTranslation(Query())).Content.Should().Be(AzureAnswer);

            CallLines.Should().BeEmpty();
        }

        [Fact]
        public async Task C15_a_test_set_ModelClient_bypasses_resolution_and_null_restores_it()
        {
            var service = Service();
            var fake = new FakeModelClient();
            service.ModelClient = fake;

            (await service.SuggestTranslation(Query())).Content.Should().Be("S Save");
            await using (await service.BeginModelScopeAsync())
                await service.SuggestTranslation(Query());
            _resolver.Calls.Should().Be(0);
            _http.Requests.Should().BeEmpty();

            service.ModelClient = null!;
            (await service.SuggestTranslation(Query())).Content.Should().Be(BlocksAgentsAnswer);
            _resolver.Calls.Should().Be(1);
        }

        [Fact]
        public async Task A_blank_source_resolves_nothing()
        {
            (await Service().SuggestTranslation(Query("  "))).Content.Should().BeNull();

            _resolver.Calls.Should().Be(0);
        }

        // ---- C11, C12, H10: provider failures stay on the resolved client ----

        [Fact]
        public async Task C11_H10_a_resolved_call_that_keeps_failing_is_retried_on_the_same_client_never_on_azure()
        {
            _http.Reply = _ => Json(HttpStatusCode.ServiceUnavailable, new { });
            var service = Service();

            var result = await service.SuggestTranslation(Query());

            result.Content.Should().BeNull();
            _http.Urls.Should().HaveCount(AssistantService.MaxAiCallsPerSuggestion).And.OnlyContain(url => url == AzureUrl);
            CallLines.Should().HaveCount(AssistantService.MaxAiCallsPerSuggestion).And.OnlyContain(line => line == BlocksAgentsLine);
            _resolver.Calls.Should().Be(1);
        }

        [Fact]
        public async Task C11_a_non_retryable_answer_is_not_repeated_anywhere()
        {
            _http.Reply = _ => Json(HttpStatusCode.Unauthorized, new { error = new { code = "invalid_api_key" } });

            (await Service().SuggestTranslation(Query())).Content.Should().BeNull();

            _http.Urls.Should().Equal(AzureUrl);
        }

        [Fact]
        public async Task C12_Ex8_a_429_pauses_new_suggestions_and_every_call_holds_a_slot_of_the_shared_gate()
        {
            var calls = 0;
            _http.Reply = request =>
            {
                if (Interlocked.Increment(ref calls) > 1) return Reply(request);
                var throttled = Json(HttpStatusCode.TooManyRequests, new { error = new { code = "429" } });
                throttled.Headers.TryAddWithoutValidation("retry-after-ms", "8000");
                return throttled;
            };
            var gate = new CountingGate();
            var service = Service(gate: gate);

            (await service.SuggestTranslation(Query())).Content.Should().Be(BlocksAgentsAnswer);
            service.Delays.Should().Equal(TimeSpan.FromSeconds(8));

            (await service.SuggestTranslation(Query())).Content.Should().Be(BlocksAgentsAnswer);

            service.Delays.Should().HaveCount(2);
            service.Delays[1].Should().BeGreaterThan(TimeSpan.FromSeconds(7), "the next suggestion waits out the pause");
            _http.Urls.Should().HaveCount(3).And.OnlyContain(url => url == AzureUrl);
            gate.Entered.Should().Be(3);
        }

        // ---- H9: two projects ----

        [Fact]
        public async Task H9_two_projects_at_once_each_use_their_own_model()
        {
            _resolver.Answer = project => Resolved($"https://{project}.openai.azure.com/openai/deployments/m/chat/completions?api-version=2024-10-21");
            var service = Service();

            async Task<string?> As(string project)
            {
                TestBlocksContext.Set(project);
                await Task.Yield();
                return (await service.SuggestTranslation(Query())).Content;
            }

            var answers = await Task.WhenAll(Task.Run(() => As("alpha")), Task.Run(() => As("beta")), Task.Run(() => As("alpha")));

            answers.Should().OnlyContain(a => a == BlocksAgentsAnswer);
            _http.Urls.Should().Contain(u => u.StartsWith("https://alpha.", StringComparison.Ordinal))
                .And.Contain(u => u.StartsWith("https://beta.", StringComparison.Ordinal)).And.HaveCount(3);
            _resolver.Projects.Should().BeEquivalentTo(new[] { "alpha", "beta", "alpha" });
        }

        // ---- A5: one resolution per suggestion and batch run ----

        [Fact]
        public async Task A5_a_suggestion_resolves_once_for_all_its_calls()
        {
            _http.Reply = _ => Json(HttpStatusCode.ServiceUnavailable, new { });

            await Service().SuggestTranslation(Query());

            _resolver.Calls.Should().Be(1);
        }

        [Fact]
        public async Task H2_A5_a_batched_run_resolves_once_and_sends_the_schema_to_the_resolved_model()
        {
            var service = Service(BatchTranslationFakes.Config(enforcement: true, (LocalizationAiSettings.ProviderKey, "BlocksAgents")),
                cache: BatchTranslationFakes.Cache());

            var result = await service.SuggestTranslations(new[] { Query("One"), Query("Two"), Query("Three") });

            result.Results.Select(r => r.Content).Should().Equal(BlocksAgentsAnswer + " One", BlocksAgentsAnswer + " Two", BlocksAgentsAnswer + " Three");
            var (request, body) = _http.Requests.Single();
            request.RequestUri!.AbsoluteUri.Should().Be(AzureUrl);
            var json = JObject.Parse(body);
            json["model"]!.Value<string>().Should().Be(ModelName);
            JToken.DeepEquals(json["response_format"]!["json_schema"]!["schema"], JObject.Parse(TranslationBatchPromptBuilder.SchemaJson)).Should().BeTrue();
            _resolver.Calls.Should().Be(1);
            CallLines.Should().Equal(BlocksAgentsLine);
        }

        [Fact]
        public async Task A_direct_AiCompletion_outside_a_suggestion_resolves_for_itself()
        {
            var service = Service();

            var text = await service.AiCompletion(new AiCompletionRequest("Translate", 0.1));

            text.Should().Be(BlocksAgentsAnswer);
            _resolver.Calls.Should().Be(1);
        }

        // ---- H8, P2, P4: the job scope ----

        [Fact]
        public async Task H8_P4_a_job_scope_resolves_once_and_keeps_the_model_after_the_cache_expired()
        {
            var clock = new ManualTimeProvider();
            var catalog = new CountingCatalog();
            var keys = new CountingKeyStore();
            var resolver = new TranslationModelResolver(Settings(), catalog, keys, new Blocks.TestSupport.RecordingLogger<TranslationModelResolver>(), clock);
            var service = Service(resolver: resolver);

            await using (await service.BeginModelScopeAsync())
            {
                (await service.SuggestTranslation(Query("One"))).Content.Should().Be(BlocksAgentsAnswer);
                clock.Advance(TimeSpan.FromMinutes(6));
                catalog.Entry = null;
                (await service.SuggestTranslations(new[] { Query("Two"), Query("Three") })).Results.Should().OnlyContain(r => r.Content == BlocksAgentsAnswer);
                (await service.AiCompletion(new AiCompletionRequest("Four", 0.1))).Should().Be(BlocksAgentsAnswer);
            }

            catalog.Reads.Should().Be(1, "P2/P4: no read inside the job scope, even after the 5-minute entry expired");
            keys.Reads.Should().Be(1);
            _http.Urls.Should().HaveCount(4).And.OnlyContain(url => url == AzureUrl);

            // After the job the expired entry is resolved again (and now fails: the entry is gone).
            (await service.SuggestTranslation(Query("Five"))).Content.Should().Be(AzureAnswer);
            catalog.Reads.Should().Be(2);
        }

        [Fact]
        public async Task H8_the_job_scope_reaches_work_started_inside_it_and_ends_when_disposed()
        {
            var service = Service();

            await using (await service.BeginModelScopeAsync())
            {
                var parallel = Enumerable.Range(0, 5).Select(i => Task.Run(() => service.SuggestTranslation(Query("Item " + i))));
                (await Task.WhenAll(parallel)).Should().OnlyContain(r => r.Content == BlocksAgentsAnswer);
            }
            _resolver.Calls.Should().Be(1);

            await service.SuggestTranslation(Query());
            _resolver.Calls.Should().Be(2, "outside the scope a suggestion resolves for itself");
        }

        [Fact]
        public async Task H8_a_scope_that_fell_back_keeps_the_azure_client_for_the_whole_job()
        {
            _resolver.Answer = _ => TranslationModelResolution.Failure(TranslationModelCauses.Timeout, ModelId, nameof(TimeoutException));
            var service = Service();

            await using (await service.BeginModelScopeAsync())
            {
                _resolver.Answer = _ => Resolved();
                await service.SuggestTranslation(Query("One"));
                await service.SuggestTranslations(new[] { Query("Two") });
            }

            _http.Urls.Should().OnlyContain(url => url == FallbackEndpoint).And.HaveCount(2);
            CallLines.Should().OnlyContain(line => line == "Localization AI call: path AzureFallback (timeout)");
            _resolver.Calls.Should().Be(1);
        }

        [Fact]
        public async Task A_nested_scope_restores_the_outer_choice_when_disposed()
        {
            var service = Service();
            await using (await service.BeginModelScopeAsync())
            {
                _resolver.Answer = _ => TranslationModelResolution.Failure(TranslationModelCauses.NoKey, ModelId);
                await using (await service.BeginModelScopeAsync())
                    (await service.SuggestTranslation(Query())).Content.Should().Be(AzureAnswer);

                (await service.SuggestTranslation(Query())).Content.Should().Be(BlocksAgentsAnswer);
            }
            _resolver.Calls.Should().Be(2);
        }

        // ---- C4, P3: resolution happens before the attempt timer ----

        [Fact]
        public async Task C4_P3_a_slow_resolution_does_not_use_up_the_per_attempt_limit()
        {
            var clock = new ManualTimeProvider();
            var release = new TaskCompletionSource<TranslationModelResolution>(TaskCreationOptions.RunContinuationsAsynchronously);
            var slow = new Mock<ITranslationModelResolver>();
            slow.Setup(r => r.ResolveAsync(It.IsAny<string>())).Returns(release.Task);
            var service = Service(resolver: slow.Object, clock: clock);

            var pending = service.SuggestTranslation(Query());
            clock.Advance(service.AttemptTimeLimit + TimeSpan.FromSeconds(4));
            release.SetResult(Resolved());

            (await pending).Content.Should().Be(BlocksAgentsAnswer);
            _http.Urls.Should().Equal(AzureUrl);
        }

        [Fact]
        public async Task A_resolver_that_throws_still_leaves_the_call_on_azure()
        {
            var broken = new Mock<ITranslationModelResolver>();
            broken.Setup(r => r.ResolveAsync(It.IsAny<string>())).ThrowsAsync(new InvalidOperationException("boom"));

            (await Service(resolver: broken.Object).SuggestTranslation(Query())).Content.Should().Be(AzureAnswer);

            CallLines.Should().Equal("Localization AI call: path AzureFallback (store_unreachable)");
        }

        [Fact]
        public async Task A_batch_run_with_nothing_to_translate_resolves_nothing()
        {
            var result = await Service().SuggestTranslations(new[] { Query("  "), Query("") });

            result.Results.Should().HaveCount(2);
            _resolver.Calls.Should().Be(0);
            _http.Requests.Should().BeEmpty();
        }

        // ---- C13 ----

        [Fact]
        public async Task C13_no_log_line_on_either_path_carries_the_key_the_url_query_or_the_text()
        {
            _http.Reply = request => request.RequestUri!.AbsoluteUri == FallbackEndpoint
                ? Json(HttpStatusCode.BadRequest, new { error = new { code = "bad", message = "Secret source text" } })
                : throw new HttpRequestException("connection reset");
            var service = Service();
            await service.SuggestTranslation(Query("Secret source text"));
            _resolver.Answer = _ => TranslationModelResolution.Failure(TranslationModelCauses.NoKey, ModelId);
            await Service().SuggestTranslation(Query("Secret source text"));

            var text = string.Join("\n", _logger.Entries.Select(e => e.Message + " " + e.Exception));
            text.Should().NotContain(ApiKeyValue).And.NotContain("api-version").And.NotContain("Secret source text").And.NotContain("azure-fallback-key");
        }
    }
}
