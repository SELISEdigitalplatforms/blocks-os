using MongoDB.Bson.Serialization.Attributes;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// Read-only projection of a Blocks Agents system model (<c>BlocksLLMModelConfigs</c> in the catalogue tenant's
    /// database), the shape Blocks Studio reads. blocks-agents owns and writes these documents; localization never
    /// writes them. <see cref="ApiBase"/> and <see cref="ApiKeyInline"/> are stored base64-encoded and are decoded by
    /// <see cref="BlocksAgentsModelCatalog"/> right after the read, so every other layer sees plain text.
    /// <see cref="ModelType"/>, <see cref="IsDefault"/>, <see cref="DefaultTemp"/> and <see cref="MaxTokens"/> are read
    /// but not used: localization's own configuration decides the model and the request.
    /// </summary>
    [BsonIgnoreExtraElements]
    public sealed class BlocksAgentModel
    {
        [BsonId]
        public string Id { get; set; } = string.Empty;

        [BsonElement("Provider")]
        public string Provider { get; set; } = string.Empty;

        [BsonElement("ModelName")]
        public string ModelName { get; set; } = string.Empty;

        [BsonElement("ModelNameLabel")]
        [BsonIgnoreIfNull]
        public string? ModelNameLabel { get; set; }

        [BsonElement("ModelType")]
        public string ModelType { get; set; } = string.Empty;

        /// <summary>The endpoint base URL, base64-encoded in the store and decoded after the read.</summary>
        [BsonElement("ApiBase")]
        public string ApiBase { get; set; } = string.Empty;

        /// <summary>The inline key (base64 in the store): used only when no key record exists for the model.</summary>
        [BsonElement("ApiKey")]
        public string ApiKeyInline { get; set; } = string.Empty;

        [BsonElement("ApiVersion")]
        [BsonIgnoreIfNull]
        public string? ApiVersion { get; set; }

        [BsonElement("IsDefault")]
        public bool IsDefault { get; set; }

        [BsonElement("DefaultTemp")]
        [BsonIgnoreIfNull]
        public double? DefaultTemp { get; set; }

        [BsonElement("MaxTokens")]
        [BsonIgnoreIfNull]
        public int? MaxTokens { get; set; }
    }
}
