using System.Globalization;
using Microsoft.Extensions.Configuration;
using MongoDB.Bson;
using MongoDB.Driver;

namespace SecretsMerge;

/// <summary>No document for the key in <c>KeyValueStores</c> or <c>Secrets</c>.</summary>
public sealed class SourceDocumentNotFoundException(string key)
    : InvalidOperationException($"No configuration document '{key}' in KeyValueStores or Secrets.");

/// <summary>
/// Reads one old configuration document the way Genesis <c>KeyValueConfigurationProvider</c> does:
/// <c>KeyValueStores {Key, Value}</c> first, else <c>Secrets {SecretKey, KeyPairs}</c>, never both; sub-documents and
/// arrays flatten to <c>Parent:Child</c> and <c>List:0</c>; null stays null; everything else is its string form.
/// </summary>
public static class SourceReader
{
    public const string KeyValueCollection = "KeyValueStores";
    public const string SecretsCollection = "Secrets";

    /// <summary>Area to the key of its document, in the root database.</summary>
    public static IReadOnlyDictionary<string, string> Sources { get; } = new Dictionary<string, string>
    {
        ["os"] = "blocks-secret-os",
        ["data"] = "blocks-secret-data",
        ["logic"] = "blocks-secret-logic",
        ["localization"] = "blocks-secret-localization",
        ["monitor"] = "blocks-secret-monitor",
    };

    public static IReadOnlyDictionary<string, string?> Read(IMongoDatabase root, string key)
    {
        ArgumentNullException.ThrowIfNull(root);

        var values = ReadKeyValueValue(root, key) ?? ReadSecretsValue(root, key)
            ?? throw new SourceDocumentNotFoundException(key);
        return Flatten(values);
    }

    /// <summary>The stored <c>Value</c> of a <c>KeyValueStores</c> document, or null when there is none (or it is null).</summary>
    internal static BsonDocument? ReadKeyValueValue(IMongoDatabase root, string key)
    {
        var document = root.GetCollection<BsonDocument>(KeyValueCollection)
            .Find(Builders<BsonDocument>.Filter.Eq("Key", key))
            .FirstOrDefault();

        if (document is null || !document.TryGetValue("Value", out var value) || value.IsBsonNull)
        {
            return null;
        }

        return value.BsonType == BsonType.Document
            ? value.AsBsonDocument
            : throw new InvalidOperationException($"'{key}' in {KeyValueCollection} must hold a document Value, found {value.BsonType}.");
    }

    private static BsonDocument? ReadSecretsValue(IMongoDatabase root, string key)
    {
        var document = root.GetCollection<BsonDocument>(SecretsCollection)
            .Find(Builders<BsonDocument>.Filter.Eq("SecretKey", key))
            .FirstOrDefault();

        if (document is null)
        {
            return null;
        }

        return document.TryGetValue("KeyPairs", out var pairs) && pairs.BsonType == BsonType.Document
            ? pairs.AsBsonDocument
            : new BsonDocument();
    }

    public static IReadOnlyDictionary<string, string?> Flatten(BsonDocument document)
    {
        var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var element in document)
        {
            Add(data, element.Name, element.Value);
        }

        return data;
    }

    private static void Add(Dictionary<string, string?> data, string key, BsonValue value)
    {
        switch (value.BsonType)
        {
            case BsonType.Document:
                foreach (var element in value.AsBsonDocument)
                {
                    Add(data, ConfigurationPath.Combine(key, element.Name), element.Value);
                }

                break;
            case BsonType.Array:
                var array = value.AsBsonArray;
                for (var i = 0; i < array.Count; i++)
                {
                    Add(data, ConfigurationPath.Combine(key, i.ToString(CultureInfo.InvariantCulture)), array[i]);
                }

                break;
            case BsonType.Null:
                data[key] = null;
                break;
            default:
                data[key] = value.ToString();
                break;
        }
    }
}
