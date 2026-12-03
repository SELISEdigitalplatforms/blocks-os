using System.Globalization;
using MongoDB.Bson;

namespace Workflow.DomainService.Nodes.TransformMergeV2
{
    /// <summary>
    /// The lodash calls n8n's Merge uses to combine items, on BSON values: <c>merge</c> / <c>mergeWith</c> (deep) and
    /// <c>assign</c> / <c>assignWith</c> (shallow). A document is a plain object and an array is an array; every other
    /// value is a plain value that replaces. With <c>skipEmpty</c> (n8n's "Minimize Empty Fields" customizer) an empty
    /// source value (null, undefined or "") does not replace a key the target already has; it is still set when the
    /// target has no such key.
    /// </summary>
    internal static class LodashMerge
    {
        /// <summary>lodash <c>merge</c> / <c>mergeWith</c> of <paramref name="source"/> into <paramref name="target"/>.</summary>
        /// <remarks>
        /// As in lodash: documents merge key by key at every level, arrays merge index by index (a shorter source
        /// array leaves the target's later entries), an array replaces a non-array, and a document merged onto an
        /// array sets only its index-like keys. Nothing from <paramref name="source"/> is shared with the target.
        /// </remarks>
        public static void Merge(BsonDocument target, BsonDocument source, bool skipEmpty) => BaseMerge(target, source, skipEmpty);

        /// <summary>lodash <c>assign</c> / <c>assignWith</c>: top-level keys only; a nested value is replaced whole.</summary>
        public static void Assign(BsonDocument target, BsonDocument source, bool skipEmpty)
        {
            foreach (var element in source)
            {
                if (skipEmpty && IsEmpty(element.Value) && target.Contains(element.Name)) continue;
                target[element.Name] = element.Value.DeepClone();
            }
        }

        /// <summary>n8n's <c>addSuffixToEntriesKeys</c> for one item: every top-level key becomes <c>key_suffix</c>.</summary>
        public static BsonDocument AddSuffix(BsonDocument json, string suffix)
        {
            var renamed = new BsonDocument();
            foreach (var element in json) renamed[$"{element.Name}_{suffix}"] = element.Value;
            return renamed;
        }

        /// <summary>The values n8n's "Minimize Empty Fields" counts as empty: undefined, null and "".</summary>
        public static bool IsEmpty(BsonValue value) =>
            value.IsBsonNull || value.IsBsonUndefined || (value.IsString && value.AsString.Length == 0);

        private static void BaseMerge(BsonValue target, BsonValue source, bool skipEmpty)
        {
            foreach (var (key, sourceValue) in Entries(source))
            {
                if (sourceValue is BsonDocument || sourceValue is BsonArray)
                {
                    MergeDeep(target, key, sourceValue, skipEmpty);
                    continue;
                }
                // The customizer keeps the target's value; with no such key lodash falls back to the source value.
                if (skipEmpty && IsEmpty(sourceValue) && TryGet(target, key, out _)) continue;
                Set(target, key, sourceValue);
            }
        }

        private static void MergeDeep(BsonValue target, string key, BsonValue sourceValue, bool skipEmpty)
        {
            TryGet(target, key, out var targetValue);
            BsonValue merged;
            if (sourceValue is BsonArray) merged = targetValue as BsonArray ?? new BsonArray();
            else if (targetValue is BsonDocument or BsonArray) merged = targetValue;
            else merged = new BsonDocument();
            BaseMerge(merged, sourceValue, skipEmpty);
            Set(target, key, merged);
        }

        private static IEnumerable<(string Key, BsonValue Value)> Entries(BsonValue container)
        {
            if (container is BsonDocument document)
            {
                foreach (var element in document) yield return (element.Name, element.Value);
            }
            else if (container is BsonArray array)
            {
                for (var i = 0; i < array.Count; i++) yield return (i.ToString(CultureInfo.InvariantCulture), array[i]);
            }
        }

        private static bool TryGet(BsonValue container, string key, out BsonValue? value)
        {
            value = null;
            if (container is BsonDocument document)
            {
                if (!document.TryGetValue(key, out var found)) return false;
                value = found;
                return true;
            }
            if (container is BsonArray array && TryIndex(key, out var index) && index < array.Count)
            {
                value = array[index];
                return true;
            }
            return false;
        }

        private static void Set(BsonValue container, string key, BsonValue value)
        {
            if (container is BsonDocument document)
            {
                document[key] = value;
                return;
            }
            // A non-index key on a JavaScript array is a property JSON never writes, so it is dropped here.
            if (container is not BsonArray array || !TryIndex(key, out var index)) return;
            // A JavaScript array grows with holes, which JSON writes as null.
            while (array.Count < index) array.Add(BsonNull.Value);
            if (index < array.Count) array[index] = value;
            else array.Add(value);
        }

        /// <summary>A canonical array index: "0" or digits without a leading zero.</summary>
        private static bool TryIndex(string key, out int index)
        {
            index = -1;
            if (key.Length == 0 || (key.Length > 1 && key[0] == '0')) return false;
            return int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out index);
        }
    }
}
