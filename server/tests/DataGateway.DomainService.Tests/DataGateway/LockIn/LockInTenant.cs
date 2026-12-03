using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.Entities.Data;
using MongoDB.Bson;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests.LockIn;

/// <summary>
/// What a lock-in run needs in the tenant's database: the drafts the GraphQL schema is built from (schema
/// definitions, validations, access policies), the data collections to seed, and the geo indexes to create.
/// </summary>
public sealed partial class LockInTenant
{
    public required List<SchemaDefinition> Schemas { get; init; }
    public List<DataValidation> Validations { get; init; } = [];
    public List<DataAccessPolicy> Policies { get; init; } = [];

    /// <summary>Collection name to the rows seeded into it.</summary>
    public Dictionary<string, List<BsonDocument>> Seed { get; init; } = [];

    /// <summary>(collection, field) pairs that get a 2dsphere index, as the schema service creates for GeoJson fields.</summary>
    public List<(string Collection, string Field)> GeoIndexes { get; init; } = [];

    /// <summary>Further collections a run reports, beyond the entity and seeded ones (for example the audit log).</summary>
    public List<string> ExtraCollections { get; } = [];

    /// <summary>The collections whose contents a run reports (every seeded or entity collection, and the extra ones).</summary>
    public IEnumerable<string> DataCollections =>
        Schemas.Where(s => s.SchemaType == SchemaType.Entity).Select(s => s.CollectionName).Concat(Seed.Keys).Concat(ExtraCollections)
            .Distinct().Order(StringComparer.Ordinal);

    private const string ProductId = "lockin-product";
    private const string AddressId = "lockin-address";
    private const string NoteId = "lockin-note";

    /// <summary>
    /// Entity <c>Product</c> (read: Custom with an RLS policy "only rows whose Owner is the caller, unless the caller has
    /// role admin"; <c>Secret</c> masked on read and refused on write and edit unless admin; write: User, which is "authenticated";
    /// edit and delete: Custom, with the same two RLS rule sets as read) and entity <c>Note</c> (public read). A new instance on every access: building a schema modifies its source.
    /// </summary>
    public static LockInTenant Standard => new()
    {
        Schemas =
        [
            new SchemaDefinition
            {
                ItemId = AddressId, SchemaName = "Address", CollectionName = "Addresses", SchemaType = SchemaType.Dto,
                Fields =
                [
                    new FieldDefinition { Name = "City", Type = "String" },
                    new FieldDefinition { Name = "Zip", Type = "String" },
                ],
            },
            new SchemaDefinition
            {
                ItemId = ProductId, SchemaName = "Product", CollectionName = "Products", SchemaType = SchemaType.Entity,
                ReadAccessLevel = SchemaAccessLevel.Custom,
                WriteAccessLevel = SchemaAccessLevel.User,
                EditAccessLevel = SchemaAccessLevel.Custom,
                DeleteAccessLevel = SchemaAccessLevel.Custom,
                Fields =
                [
                    new FieldDefinition { Name = "ItemId", Type = "String" },
                    new FieldDefinition { Name = "Title", Type = "String", IsUniqueData = true },
                    new FieldDefinition { Name = "Price", Type = "Float" },
                    new FieldDefinition { Name = "Stock", Type = "Int" },
                    new FieldDefinition { Name = "Status", Type = "Enum", EnumValues = ["Draft", "Live"] },
                    new FieldDefinition { Name = "Location", Type = "GeoJson" },
                    new FieldDefinition
                    {
                        Name = "Secret", Type = "String",
                        ReadAccessLevel = SchemaAccessLevel.Custom,
                        WriteAccessLevel = SchemaAccessLevel.Custom,
                        EditAccessLevel = SchemaAccessLevel.Custom,
                    },
                    new FieldDefinition { Name = "Owner", Type = "String" },
                    // Public on purpose: the nested fields of a DTO field that inherits Custom read come back null for everybody,
                    // admin included, today. Reading Address as a plain nested object is what these cases need.
                    new FieldDefinition { Name = "Address", Type = "Address", ReadAccessLevel = SchemaAccessLevel.Public },
                    new FieldDefinition { Name = "Tags", Type = "String", IsArray = true },
                ],
            },
            new SchemaDefinition
            {
                ItemId = NoteId, SchemaName = "Note", CollectionName = "Notes", SchemaType = SchemaType.Entity,
                ReadAccessLevel = SchemaAccessLevel.Public,
                Fields = [new FieldDefinition { Name = "ItemId", Type = "String" }, new FieldDefinition { Name = "Text", Type = "String" }],
            },
        ],
        Validations =
        [
            new DataValidation
            {
                ItemId = "lockin-validation-title", SchemaId = ProductId, FieldName = "Title",
                Validations = [new ValidationRule { Type = ValidationType.NotEmpty, IsActive = true }],
            },
        ],
        Policies =
        [
            // Row-level read, two rule sets: an admin sees every row; anybody else only the rows they own.
            Draft(PolicyType.RLS, PolicyOperation.READ, [], Group(PolicyLogicalOperator.AND, IsAdmin()), "read-admin"),
            Draft(PolicyType.RLS, PolicyOperation.READ, [],
                Group(PolicyLogicalOperator.AND, Rule(ConditionSource.AUTH, "userid", PolicyOperator.EQUAL, ConditionSource.SCHEMA_FIELD, rightOperand: "Owner")),
                "read-owner"),
            // The same two rule sets for edit and delete: a mutation only reaches the rows the caller may see in a read.
            Draft(PolicyType.RLS, PolicyOperation.EDIT, [], Group(PolicyLogicalOperator.AND, IsAdmin()), "edit-admin"),
            Draft(PolicyType.RLS, PolicyOperation.EDIT, [],
                Group(PolicyLogicalOperator.AND, Rule(ConditionSource.AUTH, "userid", PolicyOperator.EQUAL, ConditionSource.SCHEMA_FIELD, rightOperand: "Owner")),
                "edit-owner"),
            Draft(PolicyType.RLS, PolicyOperation.DELETE, [], Group(PolicyLogicalOperator.AND, IsAdmin()), "delete-admin"),
            Draft(PolicyType.RLS, PolicyOperation.DELETE, [],
                Group(PolicyLogicalOperator.AND, Rule(ConditionSource.AUTH, "userid", PolicyOperator.EQUAL, ConditionSource.SCHEMA_FIELD, rightOperand: "Owner")),
                "delete-owner"),
            // Field-level: only an admin gets Secret on read, and may send it on write and edit.
            Draft(PolicyType.CLS, PolicyOperation.READ, ["Secret"], Group(PolicyLogicalOperator.AND, IsAdmin()), "secret-read"),
            Draft(PolicyType.CLS, PolicyOperation.WRITE, ["Secret"], Group(PolicyLogicalOperator.AND, IsAdmin()), "secret-write"),
            Draft(PolicyType.CLS, PolicyOperation.EDIT, ["Secret"], Group(PolicyLogicalOperator.AND, IsAdmin()), "secret-edit"),
        ],
        Seed = new()
        {
            ["Products"] =
            [
                Product("p1", "Alpha", 10.5, 5, "Draft", 8.5417, 47.3769, "s-one", "u1", "Zurich", "8000", ["red", "new"]),
                Product("p2", "Bravo", 20.0, 0, "Draft", 8.3093, 47.0502, "s-two", "u2", "Lucerne", "6000", ["blue"]),
                Product("p3", "Charlie", 30.25, 12, "Live", 8.5817, 47.3769, "s-three", "u1", "Zurich", "8004", []),
            ],
            ["Notes"] =
            [
                new BsonDocument { { "_id", "n1" }, { "ItemId", "n1" }, { "Text", "Hello" }, { "IsDeleted", false } },
            ],
        },
        GeoIndexes = [("Products", "Location")],
    };

    /// <summary>
    /// The standard tenant plus a <c>Billing</c> field on Product, a DTO field (type Address) that sets no read level of its
    /// own and so inherits Product's Custom read. Only p1 carries a billing address. Kept apart from <see cref="Standard"/>
    /// so the cases that use that keep their meaning.
    /// </summary>
    public static LockInTenant WithInheritedDtoField
    {
        get
        {
            var tenant = Standard;
            tenant.Schemas.Single(s => s.ItemId == ProductId).Fields!.Add(new FieldDefinition { Name = "Billing", Type = "Address" });
            tenant.Seed["Products"].Single(p => p["_id"] == "p1")["Billing"] = new BsonDocument { { "City", "Bern" }, { "Zip", "3000" } };
            return tenant;
        }
    }

    /// <summary>
    /// The standard tenant plus a <c>Billing</c> DTO field (type Address, Public read) whose fields are stored as rows,
    /// as the console stores them, so the generated filter offers them: <c>Billing.City</c> is left at Inherited and
    /// <c>Billing.Zip</c> has its own Custom read level with a read column rule for admins only. Only p1 carries a
    /// billing address.
    /// </summary>
    public static LockInTenant WithProtectedDtoField
    {
        get
        {
            var tenant = Standard;
            var product = tenant.Schemas.Single(s => s.ItemId == ProductId);
            product.Fields!.Add(new FieldDefinition { Name = "Billing", Type = "Address", ReadAccessLevel = SchemaAccessLevel.Public });
            product.Fields.Add(new FieldDefinition { Name = "Billing.City", Type = "String", IsReferenceField = true, ReferenceFieldType = "Address" });
            product.Fields.Add(new FieldDefinition
            {
                Name = "Billing.Zip", Type = "String", IsReferenceField = true, ReferenceFieldType = "Address",
                ReadAccessLevel = SchemaAccessLevel.Custom,
            });
            tenant.Policies.Add(Draft(PolicyType.CLS, PolicyOperation.READ, ["Billing.Zip"], Group(PolicyLogicalOperator.AND, IsAdmin()), "billing-zip-read"));
            tenant.Seed["Products"].Single(p => p["_id"] == "p1")["Billing"] = new BsonDocument { { "City", "Bern" }, { "Zip", "3000" } };
            return tenant;
        }
    }

    /// <summary>
    /// The standard tenant, also reporting <c>ObjectAuditLogs</c>: a delete that is not a hard delete archives the removed
    /// row there, which the entity collections alone do not show. Kept apart from <see cref="Standard"/> so that the
    /// cases that use that report the same collections as before.
    /// </summary>
    public static LockInTenant WithAuditLog
    {
        get
        {
            var tenant = Standard;
            tenant.ExtraCollections.Add("ObjectAuditLogs");
            return tenant;
        }
    }

    /// <summary>A tenant with only a DTO schema: no entity, so no queries or mutations are generated.</summary>
    public static LockInTenant DtoOnly => new()
    {
        Schemas =
        [
            new SchemaDefinition
            {
                ItemId = AddressId, SchemaName = "Address", CollectionName = "Addresses", SchemaType = SchemaType.Dto,
                Fields = [new FieldDefinition { Name = "City", Type = "String" }, new FieldDefinition { Name = "Zip", Type = "String" }],
            },
        ],
    };

    /// <summary>A tenant that has defined no schemas at all.</summary>
    public static LockInTenant Empty => new() { Schemas = [] };

    private static PolicyRule IsAdmin() => Rule(ConditionSource.AUTH, "roles", PolicyOperator.CONTAIN, staticValue: "admin");

    private static DataAccessPolicy Draft(PolicyType type, PolicyOperation operation, string[] fields, PolicyRuleGroup group, string name)
    {
        var policy = Policy(type, operation, fields, group, priority: 1, name: name);
        policy.ItemId = "lockin-policy-" + name;
        policy.SchemaId = ProductId;
        policy.SchemaName = "Product";
        return policy;
    }

    private static BsonDocument Product(string id, string title, double price, int stock, string status, double lon, double lat, string secret, string owner, string city, string zip, string[] tags) =>
        new()
        {
            { "_id", id },
            { "ItemId", id },
            { "Title", title },
            { "Price", price },
            { "Stock", stock },
            { "Status", status },
            { "Location", new BsonDocument { { "type", "Point" }, { "coordinates", new BsonArray { lon, lat } } } },
            { "Secret", secret },
            { "Owner", owner },
            { "Address", new BsonDocument { { "City", city }, { "Zip", zip } } },
            { "Tags", new BsonArray(tags) },
            { "IsDeleted", false },
            // Fixed, long past: an update then shows CreatedDate unchanged and LastUpdatedDate moved to "now".
            { "CreatedDate", new BsonDateTime(SeedDate) },
            { "LastUpdatedDate", new BsonDateTime(SeedDate) },
        };

    private static readonly DateTime SeedDate = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
}
