using Blocks.Genesis.DataAccess;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Helpers;
using FluentAssertions;
using MongoDB.Bson;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests;

public class ClsWriteGuardTests
{
    private static readonly BsonDocument Stored = new()
    {
        { "_id", "r1" },
        { "Age", 30L },
        { "Contact", new BsonDocument { { "Email", "a@x.io" }, { "City", "Dhaka" } } },
        { "Tags", new BsonArray { "a", "b" } },
        { "Note", BsonNull.Value },
    };

    [Fact]
    public void ChangedPaths_IgnoresValuesSentBackAsTheyAre()
    {
        var input = new Dictionary<string, object?>
        {
            ["Age"] = 30,   // int sent, long stored
            ["Contact"] = new Dictionary<string, object?> { ["City"] = "Dhaka", ["Email"] = "a@x.io" },   // other order
            ["Tags"] = new List<object?> { "a", "b" },
            ["Note"] = null,   // null and stored null are the same
        };

        ClsWriteGuard.ChangedPaths(input, Stored).Should().BeEmpty();
    }

    [Fact]
    public void ChangedPaths_ReportsWhatDiffers_DownToTheNestedProperty()
    {
        var input = new Dictionary<string, object?>
        {
            ["Age"] = 31,
            ["Contact"] = new Dictionary<string, object?> { ["Email"] = "b@x.io", ["City"] = "Dhaka" },
            ["Tags"] = new List<object?> { "a" },
            ["Missing"] = "new",
        };

        ClsWriteGuard.ChangedPaths(input, Stored).Should().BeEquivalentTo("Age", "Contact", "Contact.Email", "Tags", "Missing");
    }

    // ---- RefusedPaths: a field whose own Create/Edit level is Custom and that no column policy covers (#271) ----

    private static readonly AccessPrincipal User = new("u1", "u1@x.io", "t1", "org-1", [], [], IsAuthenticated: true, IsRootTenant: false) { HasContext = true };
    private static readonly AccessPrincipal Admin = User with { Roles = ["admin"] };
    private static readonly AccessPrincipal Impersonated = User with { IsRootTenant = true };
    private static readonly Dictionary<string, object?> Record = new() { ["OwnerUserId"] = "u1", ["Title"] = "Alpha" };

    private static DataAccessPolicy AdminOnly(PolicyOperation operation, params string[] fields) =>
        Policy(PolicyType.CLS, operation, fields, Group(PolicyLogicalOperator.AND, Rule(ConditionSource.AUTH, "roles", PolicyOperator.CONTAIN, staticValue: "admin")));

    /// <summary>Product-like schema: <c>OwnerUserId</c> with its own Write and Edit levels, <c>Title</c> inheriting the schema's.</summary>
    private static SchemaDefinitionExtended Owned(
        SchemaAccessLevel ownWrite = SchemaAccessLevel.Custom,
        SchemaAccessLevel ownEdit = SchemaAccessLevel.Custom,
        SchemaAccessLevel schemaLevel = SchemaAccessLevel.User,
        DataAccessPolicy[]? policies = null) =>
        Schema(write: schemaLevel, edit: schemaLevel, policies: [.. policies ?? []], fields:
        [
            Field("Title"),
            Field("OwnerUserId", write: ownWrite, edit: ownEdit),
        ]);

    [Fact]
    public void RefusedPaths_OwnEditCustom_NoColumnPolicyAtAll_Refused_U1()
    {
        ClsWriteGuard.RefusedPaths(User, Owned(), PolicyOperation.EDIT, ["OwnerUserId"], Record)
            .Should().Equal("OwnerUserId");
    }

    [Fact]
    public void RefusedPaths_OwnEditCustom_EditPolicyCoversOnlyAnotherField_Refused_U2()
    {
        var schema = Owned(policies: [AdminOnly(PolicyOperation.EDIT, "Title")]);

        ClsWriteGuard.RefusedPaths(User, schema, PolicyOperation.EDIT, ["OwnerUserId"], Record).Should().Equal("OwnerUserId");
        ClsWriteGuard.RefusedPaths(Admin, schema, PolicyOperation.EDIT, ["OwnerUserId"], Record).Should().Equal("OwnerUserId");
    }

    [Fact]
    public void RefusedPaths_OwnWriteCustom_NoColumnPolicy_RefusedOnCreate_U3()
    {
        ClsWriteGuard.RefusedPaths(User, Owned(), PolicyOperation.WRITE, ["Title", "OwnerUserId"], Record)
            .Should().Equal("OwnerUserId");
    }

    [Fact]
    public void RefusedPaths_CustomOnlyByInheritance_NoColumnPolicy_Allowed_U4()
    {
        var schema = Owned(ownWrite: SchemaAccessLevel.Inherited, ownEdit: SchemaAccessLevel.Inherited, schemaLevel: SchemaAccessLevel.Custom);

        ClsWriteGuard.RefusedPaths(User, schema, PolicyOperation.EDIT, ["Title", "OwnerUserId"], Record).Should().BeEmpty();
        ClsWriteGuard.RefusedPaths(User, schema, PolicyOperation.WRITE, ["Title", "OwnerUserId"], Record).Should().BeEmpty();
    }

    [Fact]
    public void RefusedPaths_OwnCustom_CoveringPolicy_AllowedWhenItHolds_RefusedWhenNot_U5()
    {
        var schema = Owned(policies: [AdminOnly(PolicyOperation.EDIT, "OwnerUserId")]);

        ClsWriteGuard.RefusedPaths(Admin, schema, PolicyOperation.EDIT, ["OwnerUserId"], Record).Should().BeEmpty();
        ClsWriteGuard.RefusedPaths(User, schema, PolicyOperation.EDIT, ["OwnerUserId"], Record).Should().Equal("OwnerUserId");
    }

    [Fact]
    public void RefusedPaths_OwnCustom_CoveringAllPolicyHolds_Allowed_U6()
    {
        var schema = Owned(policies: [AdminOnly(PolicyOperation.ALL, "OwnerUserId")]);

        ClsWriteGuard.RefusedPaths(Admin, schema, PolicyOperation.EDIT, ["OwnerUserId"], Record).Should().BeEmpty();
        ClsWriteGuard.RefusedPaths(Admin, schema, PolicyOperation.WRITE, ["OwnerUserId"], Record).Should().BeEmpty();
    }

    [Fact]
    public void RefusedPaths_Impersonated_NothingRefused_U7()
    {
        ClsWriteGuard.RefusedPaths(Impersonated, Owned(), PolicyOperation.EDIT, ["OwnerUserId"], Record).Should().BeEmpty();
        ClsWriteGuard.RefusedPaths(Impersonated, Owned(), PolicyOperation.WRITE, ["OwnerUserId"], Record).Should().BeEmpty();
    }

    [Fact]
    public void RefusedPaths_OwnEditCustom_OwnWriteInherited_RefusedOnEditOnly_U8()
    {
        var schema = Owned(ownWrite: SchemaAccessLevel.Inherited, ownEdit: SchemaAccessLevel.Custom, schemaLevel: SchemaAccessLevel.User);

        ClsWriteGuard.RefusedPaths(User, schema, PolicyOperation.WRITE, ["OwnerUserId"], Record).Should().BeEmpty();
        ClsWriteGuard.RefusedPaths(User, schema, PolicyOperation.EDIT, ["OwnerUserId"], Record).Should().Equal("OwnerUserId");
    }

    [Fact]
    public void RefusedPaths_ChangeUnderAProtectedTopLevelField_NamesTheTopLevelField_U9()
    {
        var schema = Schema(write: SchemaAccessLevel.User, edit: SchemaAccessLevel.User, fields:
        [
            Field("Contact", "ContactInfo", edit: SchemaAccessLevel.Custom, children: [Field("Email"), Field("City")]),
        ]);

        ClsWriteGuard.RefusedPaths(User, schema, PolicyOperation.EDIT, ["Contact", "Contact.Email"], Record)
            .Should().Contain("Contact").And.NotContain("Contact.Email");
    }

    [Fact]
    public void RefusedPaths_OnlyReadOrDeletePoliciesCoverTheField_UncoveredForTheWrite_Refused_U10()
    {
        var schema = Owned(policies: [AdminOnly(PolicyOperation.READ, "OwnerUserId"), AdminOnly(PolicyOperation.DELETE, "OwnerUserId")]);

        ClsWriteGuard.RefusedPaths(Admin, schema, PolicyOperation.EDIT, ["OwnerUserId"], Record).Should().Equal("OwnerUserId");
        ClsWriteGuard.RefusedPaths(Admin, schema, PolicyOperation.WRITE, ["OwnerUserId"], Record).Should().Equal("OwnerUserId");
    }

    [Fact]
    public void RefusedPaths_NoColumnPolicyAndNoOwnCustomField_NoPerPathFieldLookup_U11()
    {
        var fields = new CountingFields { Field("Title"), Field("Stock", "Int"), Field("Contact", "ContactInfo", children: [Field("Email")]) };
        var schema = Schema(write: SchemaAccessLevel.User, edit: SchemaAccessLevel.Custom, fields: fields);
        var many = Enumerable.Range(0, 1_000).Select(i => $"Extra{i}").Append("Title").ToList();

        ClsWriteGuard.RefusedPaths(User, schema, PolicyOperation.EDIT, ["Title"], Record).Should().BeEmpty();
        var one = fields.Enumerations;
        fields.Enumerations = 0;
        ClsWriteGuard.RefusedPaths(User, schema, PolicyOperation.EDIT, many, Record).Should().BeEmpty();

        // A per-path lookup enumerates the field list once per path (Genesis GetFieldDefForPath); the fast path does not.
        one.Should().BeLessThan(2);
        fields.Enumerations.Should().Be(one, "no field lookup is made per sent path");
    }

    [Fact]
    public void RefusedPaths_NestedFieldWithItsOwnEditCustom_NoColumnPolicy_Refused_U12()
    {
        var schema = Schema(write: SchemaAccessLevel.User, edit: SchemaAccessLevel.User, fields:
        [
            Field("Title"),
            Field("Contact", "ContactInfo", children: [Field("Email", edit: SchemaAccessLevel.Custom), Field("City")]),
        ]);

        ClsWriteGuard.RefusedPaths(User, schema, PolicyOperation.EDIT, ["Contact", "Contact.Email"], Record)
            .Should().Equal("Contact.Email");
    }

    [Fact]
    public void RefusedPaths_IdAndUnknownPaths_NotRefused_U13()
    {
        ClsWriteGuard.RefusedPaths(User, Owned(), PolicyOperation.EDIT, ["_id", "NoSuchField", "OwnerUserIdX"], Record).Should().BeEmpty();
        ClsWriteGuard.RefusedPaths(User, Owned(), PolicyOperation.WRITE, ["_id", "NoSuchField"], Record).Should().BeEmpty();
    }

    /// <summary>A field list that counts how often it is enumerated through <see cref="IEnumerable{T}"/>, as a field lookup does.</summary>
    private sealed class CountingFields : List<FieldDefinitionResponse>, IEnumerable<FieldDefinitionResponse>
    {
        public int Enumerations { get; set; }

        IEnumerator<FieldDefinitionResponse> IEnumerable<FieldDefinitionResponse>.GetEnumerator()
        {
            Enumerations++;
            return GetEnumerator();
        }
    }
}
