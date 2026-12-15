using System.Net;
using System.Text;
using Localization.DomainService.Services;
using Microsoft.Extensions.Configuration;
using Newtonsoft.Json;

namespace Localization.DomainService.Tests.Services.Assistant.BlocksAgents
{
    /// <summary>Fixture values of spec #374 (Ex 1): none of them is a real id, key or host.</summary>
    internal static class BlocksAgentsFixture
    {
        public const string ModelId = "model-mini-1";
        public const string CatalogTenant = "catalog-tenant";
        public const string ApiKeyValue = "fixture-key-K-9f3c";
        public const string ApiBase = "https://x.openai.azure.com/";
        public const string ModelName = "gpt-4o-mini";
        public const string ApiVersion = "2024-12-01-preview";
        public const string AzureUrl = "https://x.openai.azure.com/openai/deployments/gpt-4o-mini/chat/completions?api-version=2024-12-01-preview";
        public const string FallbackEndpoint = "https://fallback.cognitiveservices.azure.com/openai/deployments/x/chat/completions?api-version=2024-10-21";

        public static string Base64(string plain) => Convert.ToBase64String(Encoding.UTF8.GetBytes(plain));

        /// <summary>An entry as the catalogue returns it (already decoded).</summary>
        public static BlocksAgentModel Entry(string provider = "azure", string apiBase = ApiBase, string modelName = ModelName,
            string? apiVersion = ApiVersion, string inlineKey = "") => new()
        {
            Id = ModelId,
            Provider = provider,
            ModelName = modelName,
            ModelType = "chat",
            ApiBase = apiBase,
            ApiKeyInline = inlineKey,
            ApiVersion = apiVersion
        };

        /// <summary>
        /// Localization's view: <c>Ai:*</c> keys at the top level, as the area view shows them. A null value leaves the
        /// key out.
        /// </summary>
        public static IConfiguration Settings(string? provider = "BlocksAgents", string? defaultModelId = ModelId,
            string[]? allowed = null, string? catalogTenant = CatalogTenant, string? frontendKey = null,
            params (string Key, string? Value)[] extra)
        {
            var values = new Dictionary<string, string?>
            {
                ["ChatGptTemperature"] = "0.1",
                ["AzureAIEndpoint"] = FallbackEndpoint,
                ["Salt"] = Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 })
            };
            if (provider != null) values[LocalizationAiSettings.ProviderKey] = provider;
            if (defaultModelId != null) values[LocalizationAiSettings.DefaultModelIdKey] = defaultModelId;
            if (catalogTenant != null) values[LocalizationAiSettings.CatalogTenantIdKey] = catalogTenant;
            if (frontendKey != null) values[LocalizationAiSettings.CatalogTenantFallbackKey] = frontendKey;
            var ids = allowed ?? new[] { ModelId };
            for (var i = 0; i < ids.Length; i++) values[$"{LocalizationAiSettings.AllowedModelIdsKey}:{i}"] = ids[i];
            foreach (var (key, value) in extra) values[key] = value;
            return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        }

        public static HttpResponseMessage Json(HttpStatusCode status, object body) =>
            new(status) { Content = new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json") };

        public static HttpResponseMessage Answer(string? content, string finishReason = "stop") => Json(HttpStatusCode.OK, new
        {
            choices = new[] { new { message = new { role = "assistant", content }, finish_reason = finishReason } },
            usage = new { prompt_tokens = 120, completion_tokens = 30, total_tokens = 150 }
        });
    }

    /// <summary>A catalogue that counts its reads; it can wait for a release, throw, or answer null.</summary>
    internal sealed class CountingCatalog : IBlocksAgentsModelCatalog
    {
        private int _reads;

        public BlocksAgentModel? Entry { get; set; } = BlocksAgentsFixture.Entry();
        public Exception? Throw { get; set; }
        /// <summary>When set, a read waits for it (ignoring cancellation when <see cref="IgnoreCancellation"/>).</summary>
        public TaskCompletionSource? Release { get; set; }
        public bool IgnoreCancellation { get; set; }
        public int Reads => Volatile.Read(ref _reads);
        public List<(string Tenant, string ModelId)> Requests { get; } = new();

        public async Task<BlocksAgentModel?> FindAsync(string catalogTenantId, string modelId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _reads);
            lock (Requests) Requests.Add((catalogTenantId, modelId));
            if (Release != null)
                await (IgnoreCancellation ? Release.Task : Release.Task.WaitAsync(cancellationToken));
            if (Throw != null) throw Throw;
            return Entry;
        }

        /// <summary>The entries <see cref="FindNamesAsync"/> answers from (filtered by the ids asked for).</summary>
        public List<BlocksAgentModel> Names { get; } = new();
        public List<(string Tenant, List<string> ModelIds)> NameRequests { get; } = new();

        public Task<IReadOnlyList<BlocksAgentModel>> FindNamesAsync(string catalogTenantId, IReadOnlyCollection<string> modelIds,
            CancellationToken cancellationToken)
        {
            lock (NameRequests) NameRequests.Add((catalogTenantId, modelIds.ToList()));
            if (Throw != null) throw Throw;
            IReadOnlyList<BlocksAgentModel> found = Names.Where(entry => modelIds.Contains(entry.Id)).ToList();
            return Task.FromResult(found);
        }
    }

    /// <summary>A key store that counts its reads.</summary>
    internal sealed class CountingKeyStore : IBlocksAgentsModelKeyStore
    {
        private int _reads;

        public Func<string, ModelKeyLookup> Answer { get; set; } = _ => ModelKeyLookup.Found(BlocksAgentsFixture.ApiKeyValue);
        public Exception? Throw { get; set; }
        public int Reads => Volatile.Read(ref _reads);
        public List<(string ModelId, string ProjectId, string CatalogTenant, string InlineKey)> Requests { get; } = new();

        public Task<ModelKeyLookup> FindKeyAsync(string modelId, string projectId, string catalogTenantId, string inlineKey, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _reads);
            lock (Requests) Requests.Add((modelId, projectId, catalogTenantId, inlineKey));
            if (Throw != null) throw Throw;
            return Task.FromResult(Answer(projectId));
        }
    }

    /// <summary>Records every request (URL, headers, body) and answers with <see cref="Reply"/>.</summary>
    internal sealed class RecordingHandler : HttpMessageHandler
    {
        public RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) => Reply = reply;

        public Func<HttpRequestMessage, HttpResponseMessage> Reply { get; set; }
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = new();

        public List<string> Urls { get { lock (Requests) return Requests.Select(r => r.Request.RequestUri!.AbsoluteUri).ToList(); } }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            lock (Requests) Requests.Add((request, body));
            return Reply(request);
        }
    }
}
