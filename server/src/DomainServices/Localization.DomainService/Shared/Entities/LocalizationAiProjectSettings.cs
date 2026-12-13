using MongoDB.Bson.Serialization.Attributes;

namespace Localization.DomainService.Shared.Entities
{
    /// <summary>
    /// A project's localization AI model choice: one document, <c>_id</c> <see cref="DefaultId"/>, in the collection
    /// <see cref="CollectionName"/> of the project's own database (spec #375 §6.1). A missing document, or a null or
    /// empty <see cref="ModelId"/>, means the configured default model. Read only while model selection is on.
    /// </summary>
    [BsonIgnoreExtraElements]
    public sealed class LocalizationAiProjectSettings
    {
        public const string CollectionName = "LocalizationAiSettings";
        public const string DefaultId = "default";

        [BsonId]
        public string Id { get; set; } = DefaultId;

        /// <summary>A Blocks Agents catalogue id; null saves "use the default".</summary>
        public string? ModelId { get; set; }

        /// <summary>Always true: only system models of the catalogue can be chosen.</summary>
        public bool IsSystemModel { get; set; } = true;

        public string? UpdatedBy { get; set; }

        /// <summary>UTC.</summary>
        public DateTime UpdatedDate { get; set; }
    }
}
