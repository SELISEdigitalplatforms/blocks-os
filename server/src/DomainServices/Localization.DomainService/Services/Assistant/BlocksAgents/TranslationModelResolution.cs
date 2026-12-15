namespace Localization.DomainService.Services
{
    /// <summary>
    /// The model a project's localization AI calls use: a Blocks Agents catalogue entry with its request URL and key,
    /// or the cause it could not be resolved (the calls then use the Azure fallback). Deliberately not a record, so no
    /// generated <c>ToString</c> can put the key in a log.
    /// </summary>
    public sealed class TranslationModelResolution
    {
        private TranslationModelResolution()
        {
        }

        /// <summary>Null on success; otherwise one of <see cref="TranslationModelCauses"/>.</summary>
        public string? Cause { get; private init; }

        /// <summary>The exception type name behind <see cref="TranslationModelCauses.StoreUnreachable"/> or <see cref="TranslationModelCauses.Timeout"/>.</summary>
        public string? ExceptionType { get; private init; }

        public bool Succeeded => Cause == null;

        /// <summary>The configured model id (the catalogue <c>_id</c>); null when none is configured.</summary>
        public string? ModelId { get; private init; }

        /// <summary><c>azure</c> or <c>openai</c>.</summary>
        public string Provider { get; private init; } = string.Empty;

        /// <summary>The model (or Azure deployment) name sent in the request body.</summary>
        public string ModelName { get; private init; } = string.Empty;

        public string ChatCompletionsUrl { get; private init; } = string.Empty;

        /// <summary>The host of <see cref="ChatCompletionsUrl"/>, for the per-call log line.</summary>
        public string EndpointHost { get; private init; } = string.Empty;

        public ModelAuthHeader AuthHeader { get; private init; }

        /// <summary>The API key. Held in memory only, never logged, returned or put in a message.</summary>
        public string Key { get; private init; } = string.Empty;

        public static TranslationModelResolution Success(string modelId, string provider, string modelName, Uri chatCompletionsUrl,
            ModelAuthHeader authHeader, string key) => new()
        {
            ModelId = modelId,
            Provider = provider,
            ModelName = modelName,
            ChatCompletionsUrl = chatCompletionsUrl.AbsoluteUri,
            EndpointHost = chatCompletionsUrl.Host,
            AuthHeader = authHeader,
            Key = key
        };

        public static TranslationModelResolution Failure(string cause, string? modelId, string? exceptionType = null) => new()
        {
            Cause = cause,
            ModelId = modelId,
            ExceptionType = exceptionType
        };
    }

    /// <summary>How the key is sent.</summary>
    public enum ModelAuthHeader
    {
        /// <summary>Azure OpenAI: <c>api-key: &lt;key&gt;</c>.</summary>
        ApiKey,

        /// <summary>OpenAI-compatible: <c>Authorization: Bearer &lt;key&gt;</c>.</summary>
        Bearer
    }

    /// <summary>Why a model could not be resolved (spec #374 §6.4, in step order).</summary>
    public static class TranslationModelCauses
    {
        public const string NoDefaultModel = "no_default_model";
        public const string ModelNotAllowed = "model_not_allowed";
        public const string NoCatalogTenant = "no_catalog_tenant";
        public const string NoCatalogEntry = "no_catalog_entry";
        public const string CatalogEntryInvalid = "catalog_entry_invalid";
        public const string UnsupportedProvider = "unsupported_provider";
        public const string ApiVersion = "api_version";
        public const string NoKey = "no_key";
        public const string KeyRecordUnusable = "key_record_unusable";
        public const string StoreUnreachable = "store_unreachable";
        public const string Timeout = "timeout";
    }
}
