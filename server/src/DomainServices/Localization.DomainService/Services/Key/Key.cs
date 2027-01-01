using Blocks.Genesis;
using MongoDB.Bson.Serialization.Attributes;

namespace Localization.DomainService.Services
{
    [BsonIgnoreExtraElements]
    public class Key 
    {
        [BsonId]
        public string? ItemId { get; set; }
        public string KeyName { get; set; }
        public string ModuleId { get; set; }
        public Resource[] Resources { get; set; }
        public List<string>? Routes { get; set; }
        public List<string>? GlossaryIds { get; set; }
        public bool IsPartiallyTranslated { get; set; }
        public bool IsNewKey { get; set; }
        public DateTime LastUpdateDate { get; set; }
        public DateTime CreateDate { get; set; }
        public string? Context { get; set; }
        public bool? ShouldPublish { get; set; }
        /// <summary>
        /// When true, an existing key only takes <see cref="GlossaryIds"/> from the request; its stored resources,
        /// routes and context are kept, so tagging from a stale copy cannot revert newer translations.
        /// </summary>
        [BsonIgnore]
        public bool? GlossaryIdsOnly { get; set; }
        /// <summary>
        /// Optional optimistic concurrency (D1): the <c>LastUpdateDate</c> the client read. When set on a full save of an
        /// existing key, the key is written only while its stored <c>LastUpdateDate</c> is still this value (UTC, to the
        /// millisecond); otherwise the save is refused with <see cref="KeyConcurrency.KeyChanged"/>. Ignored for a new key
        /// and for a tag-only save. Never stored.
        /// </summary>
        [BsonIgnore]
        public DateTime? ExpectedLastUpdateDate { get; set; }
        /// <summary>Glossary rules the stored translations break, per culture (read-only for clients).</summary>
        public List<Localization.DomainService.Repositories.KeyGlossaryViolation>? GlossaryViolations { get; set; }
    }
}
