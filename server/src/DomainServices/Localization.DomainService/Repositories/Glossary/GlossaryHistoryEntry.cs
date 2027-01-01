using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace Localization.DomainService.Repositories
{
    /// <summary>
    /// One recorded change to a glossary term (collection <c>GlossaryHistory</c>, tenant database). Entries are
    /// insert-only: the product never updates or deletes them, and deleting a term or a module keeps its history.
    /// </summary>
    [BsonIgnoreExtraElements]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1002:Do not expose generic lists", Justification = "A stored document; the Mongo driver reads and writes these lists.")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "A stored document; the Mongo driver sets these lists.")]
    public class GlossaryHistoryEntry
    {
        [BsonId]
        public string ItemId { get; set; } = "";
        public string GlossaryId { get; set; } = "";
        /// <summary>The name after the change; for Deleted, the name before.</summary>
        public string? GlossaryName { get; set; }
        /// <summary>One of <see cref="GlossaryHistoryActions"/>.</summary>
        public string Action { get; set; } = "";
        /// <summary>One of <see cref="GlossaryHistorySources"/>.</summary>
        public string Source { get; set; } = "";
        /// <summary>One per request; one per import job; one per TagGlossary call.</summary>
        public string OperationId { get; set; } = "";
        /// <summary>The caller's user id; null for a system change.</summary>
        public string? UserId { get; set; }
        /// <summary>UTC, set by the recorder.</summary>
        public DateTime CreateDate { get; set; }
        /// <summary>Null for Created.</summary>
        public int? VersionBefore { get; set; }
        /// <summary>Null for Deleted.</summary>
        public int? VersionAfter { get; set; }
        /// <summary>Null for Created.</summary>
        public GlossarySnapshot? Before { get; set; }
        /// <summary>Null for Deleted.</summary>
        public GlossarySnapshot? After { get; set; }
        /// <summary>The field ids whose effective values differ (<see cref="Services.GlossaryHistoryDiff"/>); never empty.</summary>
        public List<string> ChangedFields { get; set; } = new();
        /// <summary>Effective status before the change, lower case.</summary>
        public string? StatusBefore { get; set; }
        /// <summary>Effective status after the change, lower case.</summary>
        public string? StatusAfter { get; set; }
        /// <summary>ModuleAdded / ModuleRemoved only.</summary>
        public string? ModuleId { get; set; }
        /// <summary>Restored only: the entry restored.</summary>
        public string? RestoredFromId { get; set; }
        /// <summary>Deleted only: keys untagged, late tags included.</summary>
        public long? AffectedKeyCount { get; set; }
    }

    /// <summary>The stored <see cref="BlocksGlossary"/> fields as they were, without the audit fields.</summary>
    [BsonIgnoreExtraElements]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1002:Do not expose generic lists", Justification = "A stored document; the Mongo driver reads and writes these lists.")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "A stored document; the Mongo driver sets these lists.")]
    public class GlossarySnapshot
    {
        public string? Name { get; set; }
        public string? Language { get; set; }
        public string? Type { get; set; }
        public string? Context { get; set; }
        public string? AdditionalNote { get; set; }
        public bool IsGlobal { get; set; }
        public List<string>? ModuleIds { get; set; }
        [BsonRepresentation(BsonType.String)]
        public GlossaryRule? Rule { get; set; }
        public bool? CaseSensitive { get; set; }
        public List<string>? Variants { get; set; }
        public List<GlossaryTranslation>? Translations { get; set; }
        [BsonRepresentation(BsonType.String)]
        public GlossaryStatus? Status { get; set; }
        public int SchemaVersion { get; set; }
        public string? PartOfSpeech { get; set; }
        public List<string>? UsageExamples { get; set; }
        public int Version { get; set; }

        public static GlossarySnapshot From(BlocksGlossary glossary)
        {
            ArgumentNullException.ThrowIfNull(glossary);
            return new GlossarySnapshot
            {
                Name = glossary.Name,
                Language = glossary.Language,
                Type = glossary.Type,
                Context = glossary.Context,
                AdditionalNote = glossary.AdditionalNote,
                IsGlobal = glossary.IsGlobal,
                ModuleIds = glossary.ModuleIds?.ToList(),
                Rule = glossary.Rule,
                CaseSensitive = glossary.CaseSensitive,
                Variants = glossary.Variants?.ToList(),
                Translations = glossary.Translations?.Select(Copy).ToList(),
                Status = glossary.Status,
                SchemaVersion = glossary.SchemaVersion,
                PartOfSpeech = glossary.PartOfSpeech,
                UsageExamples = glossary.UsageExamples?.ToList(),
                Version = glossary.Version
            };
        }

        /// <summary>The snapshot as a stored document (no audit fields), so the terminology resolver can read it.</summary>
        public BlocksGlossary ToEntity(string? itemId = null) => new()
        {
            ItemId = itemId!,
            Name = Name!,
            Language = Language!,
            Type = Type!,
            Context = Context!,
            AdditionalNote = AdditionalNote!,
            IsGlobal = IsGlobal,
            ModuleIds = ModuleIds?.ToList(),
            Rule = Rule,
            CaseSensitive = CaseSensitive,
            Variants = Variants?.ToList(),
            Translations = Translations?.Select(Copy).ToList(),
            Status = Status,
            SchemaVersion = SchemaVersion,
            PartOfSpeech = PartOfSpeech,
            UsageExamples = UsageExamples?.ToList(),
            Version = Version
        };

        private static GlossaryTranslation Copy(GlossaryTranslation translation) => new()
        {
            Language = translation.Language,
            Value = translation.Value,
            ForbiddenValues = translation.ForbiddenValues?.ToList() ?? new()
        };
    }

    /// <summary>The stored <see cref="GlossaryHistoryEntry.Action"/> values.</summary>
    public static class GlossaryHistoryActions
    {
        public const string Created = "Created";
        public const string Updated = "Updated";
        public const string Restored = "Restored";
        public const string Deleted = "Deleted";
        public const string ModuleAdded = "ModuleAdded";
        public const string ModuleRemoved = "ModuleRemoved";

        public static readonly IReadOnlyList<string> All = new[] { Created, Updated, Restored, Deleted, ModuleAdded, ModuleRemoved };

        /// <summary>The stored spelling of <paramref name="value"/> (any letter case), or null when it is not an action.</summary>
        public static string? Parse(string? value)
        {
            var trimmed = value?.Trim();
            return All.FirstOrDefault(a => string.Equals(a, trimmed, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>The stored <see cref="GlossaryHistoryEntry.Source"/> values.</summary>
    public static class GlossaryHistorySources
    {
        public const string Save = "Save";
        public const string Import = "Import";
        public const string Restore = "Restore";
        public const string Delete = "Delete";
        public const string ModuleTagging = "ModuleTagging";
        public const string ModuleDeleted = "ModuleDeleted";
    }
}
