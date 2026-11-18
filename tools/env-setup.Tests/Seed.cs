using MongoDB.Bson;
using MongoDB.Driver;

namespace EnvSetup.Tests;

/// <summary>Documents in the shapes Genesis, IAM and the Lmt library read, for the scripts to find or add to.</summary>
public static class Seed
{
    public const string NewService = "blocks-os-net-react";
    public const string SecretValueThatMustNeverBePrinted = "do-not-print-me";

    public static readonly string[] OldHealthServices = ["blocks-os", "blocks-data", "blocks-logic", "blocks-localization", "blocks-monitor-api"];

    public static IMongoCollection<BsonDocument> Collection(IMongoClient client, string db, string name)
        => client.GetDatabase(db).GetCollection<BsonDocument>(name);

    public static void SecretDocument(IMongoClient client, string root, bool complete = true)
    {
        var value = new BsonDocument
        {
            { "Salt", SecretValueThatMustNeverBePrinted },
            { "RootTenantId", "root-tenant" },
            { "AzureAIEndpoint", "https://ai.example.test" },
            { "AzureOpenAIEncryptedSecret", "x" },
            { "AzureAIEncryptionKey", "x" },
            { "FrontendRuntime", new BsonDocument("BLOCKS_PUBLIC_API_BASE_URL", "https://api.example.test") },
            { "DataGateway", new BsonDocument { { "GraphQL", new BsonDocument("MaxPageSize", "100") }, { "Rest", new BsonDocument("MaxPageSize", "50") } } },
        };
        if (!complete)
        {
            value.Remove("AzureAIEncryptionKey");
            value.Remove("DataGateway");
        }

        Collection(client, root, "KeyValueStores").InsertOne(new BsonDocument
        {
            { "_id", Guid.NewGuid().ToString() },
            { "Key", "blocks-secret-os-net-react" },
            { "Value", value },
        });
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
                { "Endpoint", service == NewService ? "https://os.example.test/ping" : $"https://{service}.example.test/ping" },
                { "HealthCheckEnabled", true },
                { "PingIntervalSeconds", 60 },
            });
        }
    }

    public static void Actions(IMongoClient client, string root)
        => Collection(client, root, "KeyValueStores").InsertOne(new BsonDocument { { "_id", Guid.NewGuid().ToString() }, { "Key", "actions" }, { "Value", new BsonDocument() } });

    public static void LmtArchiveRestoreConfiguration(IMongoClient client, string root)
        => Collection(client, root, "LmtArchiveRestoreConfigurations").InsertOne(new BsonDocument { { "_id", Guid.NewGuid().ToString() }, { "Container", "lmt" }, { "HotDataRetentionPeriodInDays", 30 } });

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

    public static List<BsonDocument> LocalizationPermissionRows()
    {
        var file = Path.Combine(MongoshFixture.RepoRoot(), "tools", "env-setup", "localization-permissions.seed.json");
        return BsonDocument.Parse("{ \"rows\": " + File.ReadAllText(file) + " }")["rows"].AsBsonArray.Select(v => v.AsBsonDocument).ToList();
    }

    /// <summary>
    /// Genesis 4.6.4 <c>OnboardingApiAccessMiddleware.IsOsAllowedApi</c>: the request path trimmed of '/', looked up in the
    /// stored entries as they are (not trimmed) with OrdinalIgnoreCase.
    /// </summary>
    public static bool GenesisAllows(IEnumerable<string> stored, string requestPath)
        => stored.ToHashSet(StringComparer.OrdinalIgnoreCase).Contains(requestPath.Trim('/'));

    /// <summary>A root database in which everything the preflight looks for exists.</summary>
    public static void EverythingForPreflight(IMongoClient client, string root, string tenantDb)
    {
        SecretDocument(client, root);
        HealthRows(client, root, "blocks-os", NewService);
        Actions(client, root);
        LmtArchiveRestoreConfiguration(client, root);
        AllowList(client, root, "api/Project/Create", "api/os/Project/Create");
        Tenant(client, root, "tenant-a", tenantDb);
        Collection(client, tenantDb, "Permissions").InsertMany(LocalizationPermissionRows());
    }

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
