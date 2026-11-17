using Blocks.Genesis;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Blocks.TestSupport;

/// <summary>
/// The seed behind the Project/Get, Project/Gets, People/Gets and Service/GetAll parity fixtures: the fixtures were recorded
/// from logic's old Identifier code on exactly this data (PlatformDefault applications, a transferred owner, an
/// <c>IsProduction</c> document, a document without <c>IsDisabled</c>, shared and unshared projects, six users).
/// </summary>
public static class LogicIdentifierSeed
{
    public const string RootSalt = "salt-root";
    public const string ContextSalt = "salt-ctx";

    public static BsonDocument App(string domain, string cookie, bool verified, string domainType) => new()
    {
        { "Domain", domain }, { "CookieDomain", cookie }, { "IsDomainVerified", verified },
        { "DomainType", BsonValue.Create(Enum.Parse<DomainType>(domainType)) },
    };

    private static BsonDocument Tenant(string tenantId, string group, string createdBy, string updated, bool? disabled, bool production, string env, params BsonDocument[] apps)
    {
        var doc = new BsonDocument
        {
            { "_id", "p-" + tenantId }, { "TenantId", tenantId }, { "TenantGroupId", group }, { "Name", "Name " + tenantId },
            { "CreatedBy", createdBy }, { "LastUpdatedBy", updated }, { "Environment", env }, { "IsProduction", production },
            { "CreatedDate", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) }, { "OrganizationId", "default" },
            { "IsDomainVerified", apps.Length > 0 }, { "CookieDomain", ".example.com" }, { "IsCookieEnable", true }, { "CustomDomain", "" },
            { "Applications", new BsonArray(apps) }, { "Tags", new BsonArray() },
        };
        if (disabled.HasValue)
        {
            doc["IsDisabled"] = disabled.Value;
        }

        return doc;
    }

    public static async Task SeedProjectsAsync(IMongoDatabase root)
    {
        var custom = App("app.example.com", ".example.com", true, "Custom");
        var iam = App("iam.platform.example", ".platform.example", true, "PlatformDefault");
        var studio = App("studio.platform.example", ".platform.example", true, "PlatformDefault");
        await root.GetCollection<BsonDocument>("Tenants").InsertManyAsync(
        [
            Tenant("t-own", "g-1", "u-1", "2026-03", false, true, "dev", custom, iam, studio),
            Tenant("t-own2", "g-1", "u-1", "2026-02", false, false, "stg", iam),
            Tenant("t-shared", "g-2", "u-9", "2026-05", false, false, "dev", custom, iam),
            Tenant("t-shared-b", "g-2", "u-9", "2026-04", false, true, "prod", custom),
            // The owner changed by a transfer: CreatedBy still names the first owner, ProjectPeoples.IsCreator the current one.
            Tenant("t-transfer", "g-3", "u-old", "2026-06", false, false, "dev", custom, iam),
            Tenant("t-disabled", "g-4", "u-1", "2026-01", true, false, "dev", custom),
            Tenant("t-nofield", "g-5", "u-1", "2026-01", null, false, "dev", custom),
        ]);
        await root.GetCollection<BsonDocument>("BlocksGuids").InsertManyAsync(
        [
            new BsonDocument { { "_id", "bg-1" }, { "TenantGroupId", "g-1" }, { "OriginalValue", "o1" }, { "EncodedValue", "ENC1" } },
            new BsonDocument { { "_id", "bg-3" }, { "TenantGroupId", "g-3" }, { "OriginalValue", "o3" }, { "EncodedValue", "ENC3" } },
        ]);
        await SeedPeopleRowsAsync(root);
    }

    private static BsonDocument Row(string id, string user, string tenant, bool sent, bool confirmed, bool creator, params string[] policies) => new()
    {
        { "_id", id }, { "UserId", user }, { "Email", user + "@x.com" }, { "TenantId", tenant }, { "IsInvitationSent", sent },
        { "IsInvitationConfirmed", confirmed }, { "IsCreator", creator }, { "AccessPolicies", new BsonArray(policies) },
    };

    private static async Task SeedPeopleRowsAsync(IMongoDatabase db)
    {
        await db.GetCollection<BsonDocument>("ProjectPeoples").InsertManyAsync(
        [
            Row("r1", "u-1", "t-own", true, true, true),
            Row("r2", "u-2", "t-own", true, true, false),
            Row("r3", "u-3", "t-own", true, false, false),
            Row("r4", "u-4", "t-own", true, true, false),
            Row("r5", "u-5", "t-own", true, true, false),
            Row("r6", "u-2", "t-own2", true, true, false),
            Row("r7", "u-6", "t-own2", true, true, false),
            Row("r8", "u-1", "t-shared", true, true, false, "read", "write"),
            Row("r9", "u-1", "t-transfer", true, true, true),
        ]);
    }

    private static BsonDocument User(string id, string email, string first, string last, bool active, bool? verified)
    {
        var doc = new BsonDocument
        {
            { "_id", id }, { "ItemId", id }, { "Email", email }, { "FirstName", first }, { "LastName", last }, { "Salutation", "Mx" },
            { "ProfileImageUrl", "https://img/" + id }, { "Active", active }, { "Language", "en-US" },
        };
        if (verified.HasValue)
        {
            doc["IsVarified"] = verified.Value;
        }

        return doc;
    }

    /// <summary>The people of a project group live in the tenant database of the caller.</summary>
    public static async Task SeedPeopleAsync(IMongoDatabase tenantDb)
    {
        await tenantDb.GetCollection<BsonDocument>("Users").InsertManyAsync(
        [
            User("u-1", "owner@x.com", "Olivia", "Owner", true, true),
            User("u-2", "al@x.com", "Al", "Ng", true, true),
            User("u-3", "carol@corp.io", "Carol", "Dent", false, null),
            User("u-4", "dana@corp.io", "Dana", "Alvarez", true, false),
            User("u-5", "ed@x.com", "Ed", "O'Neil", true, true),
            User("u-6", "f.lee@x.com", "Fay", "Lee", true, null),
        ]);
    }

    /// <summary>Services: the tenant copy (the old place) and the root copy differ so the database that was read shows.</summary>
    public static async Task SeedServicesAsync(IMongoDatabase db, string tag, Func<string, string> encrypt, string referenceId)
    {
        await db.GetCollection<BsonDocument>("BlocksManagedServices").InsertManyAsync(
        [
            Svc("s-" + tag + "-1", "ctx-t", tag + "-plain", encrypt("Endpoint=sb://" + tag + "-1/"), null),
            Svc("s-" + tag + "-2", "ctx-t", tag + "-ref", "", referenceId),
            Svc("s-" + tag + "-3", "row-t", tag + "-rowtenant-ref", "", referenceId),
            Svc("s-" + tag + "-4", "other-t", tag + "-other", encrypt("Endpoint=sb://" + tag + "-4/"), null),
        ]);
    }

    private static BsonDocument Svc(string id, string tenant, string name, string cipher, string? reference)
    {
        var doc = new BsonDocument
        {
            { "_id", id }, { "ServiceId", id }, { "Name", name }, { "TenantId", tenant }, { "Description", "d" },
            { "ServiceBusConnectionString", cipher }, { "ServiceType", "backend" },
            { "CreatedDate", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) },
        };
        if (reference is not null)
        {
            doc["ServiceBusConnectionStringReference"] = reference;
        }

        return doc;
    }
}
