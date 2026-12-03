using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.Entities.Data;

namespace DataGateway.DomainService.Tests.LockIn;

// #271's tenants: a field whose own Create/Edit level is Custom and that no column policy covers. Built from
// Standard, which stays as it is.
public sealed partial class LockInTenant
{
    /// <summary>
    /// The standard tenant plus Product field <c>OwnerUserId</c> (own Write and Edit Custom), seeded with each row's
    /// <c>Owner</c>, and <c>Address</c> with its own Edit Custom. Product keeps its Secret column policies, so column
    /// policies exist, but none covers <c>OwnerUserId</c> or <c>Address</c>.
    /// </summary>
    public static LockInTenant WithUncoveredCustomField
    {
        get
        {
            var tenant = Standard;
            var product = tenant.Schemas.Single(s => s.ItemId == ProductId);
            product.Fields!.Add(new FieldDefinition
            {
                Name = "OwnerUserId", Type = "String",
                WriteAccessLevel = SchemaAccessLevel.Custom,
                EditAccessLevel = SchemaAccessLevel.Custom,
            });
            product.Fields.Single(f => f.Name == "Address").EditAccessLevel = SchemaAccessLevel.Custom;
            foreach (var row in tenant.Seed["Products"])
                row["OwnerUserId"] = row["Owner"];
            return tenant;
        }
    }

    /// <summary>
    /// <see cref="WithUncoveredCustomField"/> without Product's column policies: no column policy at all, the reported
    /// case.
    /// </summary>
    public static LockInTenant WithUncoveredCustomFieldOnly
    {
        get
        {
            var tenant = WithUncoveredCustomField;
            tenant.Policies.RemoveAll(p => p.SchemaId == ProductId && p.PolicyType == PolicyType.CLS);
            return tenant;
        }
    }

    /// <summary><see cref="WithUncoveredCustomFieldOnly"/> with Product's own Write and Edit levels Public, for anonymous callers.</summary>
    public static LockInTenant WithUncoveredCustomFieldPublic
    {
        get
        {
            var tenant = WithUncoveredCustomFieldOnly;
            var product = tenant.Schemas.Single(s => s.ItemId == ProductId);
            product.WriteAccessLevel = SchemaAccessLevel.Public;
            product.EditAccessLevel = SchemaAccessLevel.Public;
            return tenant;
        }
    }
}
