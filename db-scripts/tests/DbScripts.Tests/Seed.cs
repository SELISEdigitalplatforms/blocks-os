using System.Globalization;
using System.Text.RegularExpressions;
using Blocks.Genesis;
using Microsoft.Extensions.Configuration;
using MongoDB.Bson;
using MongoDB.Driver;

namespace DbScripts.Tests;

/// <summary>Documents in the shapes Genesis and IAM read, for the scripts to find or add to. Fake values only.</summary>
public static class Seed
{
    public const string SecretKey = "blocks-secret-os-net-react";

    public static readonly string[] Areas = ["os", "data", "logic", "localization", "monitor"];

    public static IMongoCollection<BsonDocument> Collection(IMongoClient client, string db, string name)
        => client.GetDatabase(db).GetCollection<BsonDocument>(name);

    /// <summary>An old secret document: <c>KeyValueStores { Key, Value }</c>, or <c>Secrets { SecretKey, KeyPairs }</c>.</summary>
    public static void Source(IMongoClient client, string root, string area, BsonDocument values, bool inSecrets = false)
    {
        var key = "blocks-secret-" + area;
        if (inSecrets)
        {
            Collection(client, root, "Secrets").ReplaceOne(
                new BsonDocument("SecretKey", key), new BsonDocument { { "SecretKey", key }, { "KeyPairs", values } }, new ReplaceOptions { IsUpsert = true });
        }
        else
        {
            Collection(client, root, "KeyValueStores").ReplaceOne(
                new BsonDocument("Key", key), new BsonDocument { { "Key", key }, { "Value", values } }, new ReplaceOptions { IsUpsert = true });
        }
    }

    /// <summary>All five old documents: the given ones, an empty document for every other area.</summary>
    public static void Sources(IMongoClient client, string root, params (string Area, BsonDocument Values)[] given)
    {
        foreach (var area in Areas)
        {
            var match = given.Where(g => g.Area == area).Select(g => g.Values).FirstOrDefault();
            Source(client, root, area, match ?? new BsonDocument());
        }
    }

    public static BsonDocument? SecretEntry(IMongoClient client, string root)
        => Collection(client, root, "KeyValueStores").Find(new BsonDocument("Key", SecretKey)).SingleOrDefault();

    /// <summary>The stored secret document's flat keys, read as the former C# secret-merge tool read a document.</summary>
    public static Dictionary<string, string?> StoredSecret(IMongoClient client, string root)
        => Flat.Of((SecretEntry(client, root) ?? throw new InvalidOperationException("no secret document"))["Value"].AsBsonDocument);

    /// <summary>A configuration document loaded with Genesis's own loader, as flat keys.</summary>
    public static Dictionary<string, string?> Genesis(MongoshFixture mongo, string root, string key)
    {
        var secret = new BlocksSecret { DatabaseConnectionString = mongo.ConnectionString, RootDatabaseName = root };
        var configuration = new ConfigurationBuilder().AddKeyValueConfiguration(secret, key, optional: false).Build();
        var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        void Walk(IConfiguration section)
        {
            foreach (var child in section.GetChildren())
            {
                if (child.Value is not null || !child.GetChildren().Any())
                {
                    data[child.Path] = child.Value;
                }

                Walk(child);
            }
        }

        Walk(configuration);
        return data;
    }

    public static void HealthRows(IMongoClient client, string root, params string[] services)
    {
        var rows = Collection(client, root, "BlocksServicesHealthConfigurations");
        foreach (var service in services)
        {
            rows.InsertOne(new BsonDocument
            {
                { "_id", ObjectId.GenerateNewId() },
                { "ServiceName", service },
                { "ItemId", Guid.NewGuid().ToString() },
                { "Endpoint", $"https://{service}.example.test/ping" },
                { "HealthCheckEnabled", true },
                { "PingIntervalSeconds", 60 },
            });
        }
    }

    public static void AllowList(IMongoClient client, string root, params string[] paths)
        => Collection(client, root, "IdentityConfigurations").InsertOne(new BsonDocument { { "_id", Guid.NewGuid().ToString() }, { "AllowedApis", new BsonArray(paths) } });

    public static string[] AllowedApis(IMongoClient client, string root)
        => Collection(client, root, "IdentityConfigurations").Find(FilterDefinition<BsonDocument>.Empty).First()["AllowedApis"].AsBsonArray.Select(v => v.AsString).ToArray();

    public static BsonDocument Tenant(IMongoClient client, string root, string tenantId, string dbName, bool disabled = false, bool withPermissions = true, string? connectionString = null)
    {
        var tenant = new BsonDocument { { "_id", Guid.NewGuid().ToString() }, { "TenantId", tenantId }, { "DBName", dbName }, { "DbConnectionString", connectionString ?? MongoshFixture.RootUri + "/?authSource=admin" }, { "IsDisabled", disabled } };
        Collection(client, root, "Tenants").InsertOne(tenant);
        if (withPermissions)
        {
            // IAM seeds a tenant's Permissions with its own rows; one unrelated row stands for them.
            Collection(client, dbName, "Permissions").InsertOne(new BsonDocument { { "_id", Guid.NewGuid().ToString() }, { "Resource", "blocks-iam::something" }, { "OrganizationId", "default" }, { "Roles", new BsonArray() } });
        }

        return tenant;
    }

    /// <summary>The fake permission rows of Fixtures/tenant-permissions.seed.json.</summary>
    public static IReadOnlyList<BsonDocument> PermissionRows()
        => BsonDocument.Parse("{ \"rows\": " + MongoshFixture.Fixture("tenant-permissions.seed.json") + " }")["rows"].AsBsonArray.Select(v => v.AsBsonDocument).ToList();

    /// <summary>Every collection of a database as one string, to prove a script left the data alone.</summary>
    public static string Dump(IMongoClient client, string db)
    {
        var database = client.GetDatabase(db);
        var parts = new List<string>();
        foreach (var name in database.ListCollectionNames().ToList().Order(StringComparer.Ordinal))
        {
            var docs = database.GetCollection<BsonDocument>(name).Find(FilterDefinition<BsonDocument>.Empty).ToList();
            parts.Add(name + ":" + string.Join("|", docs.Select(d => d.ToJson()).Order(StringComparer.Ordinal)));
        }

        return string.Join("\n", parts);
    }
}

/// <summary>
/// The flattening the former C# secret-merge tool did, kept as the reference the script must equal: sub-documents and
/// arrays to <c>Parent:Child</c> and <c>List:0</c>, null stays null, everything else <see cref="BsonValue.ToString"/>.
/// </summary>
public static class Flat
{
    public static Dictionary<string, string?> Of(BsonDocument document)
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

/// <summary>The secret merge report lines of seed-root.js: <c>  key &lt;Status&gt; &lt;Key&gt;  [areas]</c>.</summary>
public sealed partial record ReportLine(string Status, string Key, IReadOnlyList<string> Areas)
{
    public static IReadOnlyList<ReportLine> Of(ScriptResult result)
        => result.Output.Split('\n')
            .Select(l => Pattern().Match(l.TrimEnd('\r')))
            .Where(m => m.Success)
            .Select(m => new ReportLine(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value.Split(", ", StringSplitOptions.RemoveEmptyEntries)))
            .ToList();

    public static ReportLine For(ScriptResult result, string key) => Of(result).Single(r => r.Key == key);

    [GeneratedRegex(@"^  key (\S+)\s+(.+?)  \[(.*)\]$")]
    private static partial Regex Pattern();
}
