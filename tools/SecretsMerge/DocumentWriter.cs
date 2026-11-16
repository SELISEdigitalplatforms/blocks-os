using System.Globalization;
using Blocks.Hosting.Configuration;
using MongoDB.Bson;
using MongoDB.Driver;

namespace SecretsMerge;

/// <summary>The target document exists and replace was not asked for.</summary>
public sealed class DocumentExistsException()
    : InvalidOperationException($"'{ServiceSecretDocument.Key}' already exists in {SourceReader.KeyValueCollection}; use --replace to overwrite it.");

/// <summary>Writes the merged keys as <c>KeyValueStores { Key: "blocks-secret-os-net-react", Value: { ... } }</c>.</summary>
public static class DocumentWriter
{
    public static async Task WriteAsync(IMongoDatabase root, IReadOnlyDictionary<string, string?> flat, bool replace)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(flat);

        var value = Unflatten(flat);
        var collection = root.GetCollection<BsonDocument>(SourceReader.KeyValueCollection);
        var filter = Builders<BsonDocument>.Filter.Eq("Key", ServiceSecretDocument.Key);
        var now = DateTime.UtcNow;

        if (!replace)
        {
            if (await collection.Find(filter).AnyAsync())
            {
                throw new DocumentExistsException();
            }

            await collection.InsertOneAsync(NewEntry(value, now));
            return;
        }

        // Same shape Genesis's key-value store writes (upsert by Key), so an existing entry keeps its id and creation date.
        var entry = NewEntry(value, now);
        var update = Builders<BsonDocument>.Update
            .SetOnInsert("_id", entry["_id"])
            .SetOnInsert("CreatedDate", now)
            .SetOnInsert("CreatedBy", entry["CreatedBy"])
            .SetOnInsert("OrganizationId", "default")
            .SetOnInsert("Tags", new BsonArray())
            .Set("Value", value)
            .Set("LastUpdatedDate", now)
            .Set("LastUpdatedBy", entry["LastUpdatedBy"]);
        await collection.UpdateOneAsync(filter, update, new UpdateOptions { IsUpsert = true });
    }

    /// <summary>The flat keys of the stored document, or null when it does not exist.</summary>
    public static IReadOnlyDictionary<string, string?>? ReadExisting(IMongoDatabase root)
    {
        var value = SourceReader.ReadKeyValueValue(root, ServiceSecretDocument.Key);
        return value is null ? null : SourceReader.Flatten(value);
    }

    private static BsonDocument NewEntry(BsonDocument value, DateTime now) => new()
    {
        { "_id", ObjectId.GenerateNewId().ToString() },
        { "CreatedDate", now },
        { "LastUpdatedDate", now },
        { "CreatedBy", "SecretsMerge" },
        { "LastUpdatedBy", "SecretsMerge" },
        { "OrganizationId", "default" },
        { "Tags", new BsonArray() },
        { "Key", ServiceSecretDocument.Key },
        { "Value", value },
    };

    /// <summary>Builds the nested document; a node whose children are 0..n-1 becomes an array.</summary>
    internal static BsonDocument Unflatten(IReadOnlyDictionary<string, string?> flat)
    {
        var root = new Node();
        foreach (var (key, value) in flat.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase))
        {
            var node = root;
            foreach (var segment in key.Split(':'))
            {
                if (node.Leaf)
                {
                    throw new InvalidOperationException($"'{key}' cannot be stored: a parent key already holds a value.");
                }

                if (!node.Children.TryGetValue(segment, out var child))
                {
                    child = new Node();
                    node.Children[segment] = child;
                }

                node = child;
            }

            if (node.Leaf || node.Children.Count > 0)
            {
                throw new InvalidOperationException($"'{key}' cannot be stored: it holds both a value and sub-keys.");
            }

            node.Leaf = true;
            node.Value = value;
        }

        return ToDocument(root);
    }

    private static BsonDocument ToDocument(Node node)
    {
        var document = new BsonDocument();
        foreach (var (name, child) in node.Children)
        {
            document[name] = ToBson(child);
        }

        return document;
    }

    private static BsonValue ToBson(Node node)
    {
        if (node.Leaf)
        {
            return node.Value is null ? BsonNull.Value : new BsonString(node.Value);
        }

        var indexes = node.Children.Keys
            .Select(k => int.TryParse(k, NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? i : -1)
            .ToList();
        var isArray = indexes.Count > 0
            && indexes.All(i => i >= 0)
            && indexes.OrderBy(i => i).SequenceEqual(Enumerable.Range(0, indexes.Count))
            && node.Children.Keys.All(k => k == int.Parse(k, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));

        if (!isArray)
        {
            return ToDocument(node);
        }

        var array = new BsonArray();
        foreach (var index in Enumerable.Range(0, indexes.Count))
        {
            array.Add(ToBson(node.Children[index.ToString(CultureInfo.InvariantCulture)]));
        }

        return array;
    }

    private sealed class Node
    {
        public Dictionary<string, Node> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool Leaf { get; set; }

        public string? Value { get; set; }
    }
}
