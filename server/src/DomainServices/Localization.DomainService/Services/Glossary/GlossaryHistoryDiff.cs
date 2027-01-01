using Localization.DomainService.Repositories;

namespace Localization.DomainService.Services
{
    /// <summary>One field whose effective value differs; values as string arrays ([] when empty or missing).</summary>
    public sealed record GlossaryFieldChange(string Field, IReadOnlyList<string> Before, IReadOnlyList<string> After);

    /// <summary>
    /// The change list of a glossary history entry. Values are compared as the matcher and the read DTO see them
    /// (<see cref="GlossaryTerminologyResolver"/>, the definition without its rule marker, the internal note without
    /// Track A JSON), so a document that is not migrated yet shows no spurious change. Version, LastUpdate*,
    /// NormalizedName and SchemaVersion are never compared.
    /// </summary>
    public static class GlossaryHistoryDiff
    {
        public const string Name = "name";
        public const string Rule = "rule";
        public const string Status = "status";
        public const string CaseSensitive = "caseSensitive";
        public const string Variants = "variants";
        public const string Definition = "definition";
        public const string InternalNote = "internalNote";
        public const string PartOfSpeech = "partOfSpeech";
        public const string UsageExamples = "usageExamples";
        public const string Type = "type";
        public const string Language = "language";
        public const string Scope = "scope";
        public const string Modules = "modules";

        private const string _translationPrefix = "translations.";
        private const string _valueSuffix = ".value";
        private const string _forbiddenSuffix = ".forbiddenValues";

        public static string TranslationValue(string culture) => _translationPrefix + culture + _valueSuffix;
        public static string TranslationForbidden(string culture) => _translationPrefix + culture + _forbiddenSuffix;

        private sealed record FieldValue(string[] Values, bool OrderInsensitive);

        /// <summary>The fields whose effective values differ, in field order (translations by culture, ordinal).</summary>
        public static IReadOnlyList<GlossaryFieldChange> Diff(BlocksGlossary? before, BlocksGlossary? after)
        {
            var old = Values(before);
            var current = Values(after);
            var changes = new List<GlossaryFieldChange>();
            foreach (var field in FieldOrder(old.Keys.Concat(current.Keys)))
            {
                old.TryGetValue(field, out var o);
                current.TryGetValue(field, out var c);
                var orderInsensitive = (o ?? c)!.OrderInsensitive;
                var beforeValues = o?.Values ?? Array.Empty<string>();
                var afterValues = c?.Values ?? Array.Empty<string>();
                if (!SameValues(beforeValues, afterValues, orderInsensitive))
                    changes.Add(new GlossaryFieldChange(field, beforeValues, afterValues));
            }
            return changes;
        }

        /// <summary><see cref="Diff(BlocksGlossary?, BlocksGlossary?)"/> of two recorded snapshots.</summary>
        public static IReadOnlyList<GlossaryFieldChange> Diff(GlossarySnapshot? before, GlossarySnapshot? after) =>
            Diff(before?.ToEntity(), after?.ToEntity());

        /// <summary>The effective status in lower case ("draft", "approved", "deprecated"), or null without a document.</summary>
        public static string? EffectiveStatus(BlocksGlossary? glossary) =>
            glossary == null ? null : GlossaryWireValues.ToWire(GlossaryTerminologyResolver.Resolve(glossary).Status);

        /// <summary>
        /// The internal note as people see it: the plain note of Track A JSON, else the stored text (also for
        /// terminology JSON of an unknown version, which is kept as written).
        /// </summary>
        public static string? EffectiveNote(BlocksGlossary glossary, EffectiveTerminology terminology)
        {
            ArgumentNullException.ThrowIfNull(glossary);
            ArgumentNullException.ThrowIfNull(terminology);
            return terminology.IsUnsupported ? glossary.AdditionalNote : terminology.Note;
        }

        private static Dictionary<string, FieldValue> Values(BlocksGlossary? glossary)
        {
            var values = new Dictionary<string, FieldValue>(StringComparer.Ordinal);
            if (glossary == null) return values;

            var terminology = GlossaryTerminologyResolver.Resolve(glossary);
            values[Name] = Scalar(glossary.Name);
            values[Rule] = Scalar(GlossaryWireValues.ToWire(terminology.Rule));
            values[Status] = Scalar(GlossaryWireValues.ToWire(terminology.Status));
            values[CaseSensitive] = Scalar(Bool(terminology.CaseSensitive));
            values[Variants] = List(terminology.Variants, orderInsensitive: true);

            foreach (var translation in terminology.Translations.Where(t => t != null))
            {
                var culture = translation.Language ?? "";
                // The first entry of a culture wins, as the matcher's exact-culture lookup does.
                values.TryAdd(TranslationValue(culture), Scalar(translation.Value));
                values.TryAdd(TranslationForbidden(culture), List(translation.ForbiddenValues, orderInsensitive: true));
            }

            values[Definition] = Scalar(terminology.Definition);
            values[InternalNote] = Scalar(EffectiveNote(glossary, terminology));
            values[PartOfSpeech] = Scalar(glossary.PartOfSpeech);
            values[UsageExamples] = List(glossary.UsageExamples, orderInsensitive: false);
            values[Type] = Scalar(glossary.Type);
            values[Language] = Scalar(glossary.Language);
            values[Scope] = Scalar(Bool(glossary.IsGlobal));
            values[Modules] = List(glossary.ModuleIds, orderInsensitive: true);
            return values;
        }

        private static readonly string[] _leadingFields = { Name, Rule, Status, CaseSensitive, Variants };
        private static readonly string[] _trailingFields = { Definition, InternalNote, PartOfSpeech, UsageExamples, Type, Language, Scope, Modules };

        /// <summary>The field order of the spec: the leading fields, the translation fields by culture, then the rest.</summary>
        private static IEnumerable<string> FieldOrder(IEnumerable<string> fields)
        {
            var all = fields.ToHashSet(StringComparer.Ordinal);
            var translations = all
                .Where(f => f.StartsWith(_translationPrefix, StringComparison.Ordinal))
                .OrderBy(f => f, StringComparer.Ordinal);
            return _leadingFields.Where(all.Contains).Concat(translations).Concat(_trailingFields.Where(all.Contains));
        }

        private static bool SameValues(string[] before, string[] after, bool orderInsensitive)
        {
            if (before.Length != after.Length) return false;
            if (!orderInsensitive) return before.SequenceEqual(after, StringComparer.Ordinal);
            return before.OrderBy(v => v, StringComparer.Ordinal).SequenceEqual(after.OrderBy(v => v, StringComparer.Ordinal), StringComparer.Ordinal);
        }

        private static string Bool(bool value) => value ? "true" : "false";

        private static FieldValue Scalar(string? value) =>
            new(string.IsNullOrEmpty(value) ? Array.Empty<string>() : new[] { value }, false);

        private static FieldValue List(IEnumerable<string>? values, bool orderInsensitive) =>
            new(values?.Where(v => !string.IsNullOrEmpty(v)).ToArray() ?? Array.Empty<string>(), orderInsensitive);
    }
}
