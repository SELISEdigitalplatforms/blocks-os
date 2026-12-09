using Blocks.Genesis.Entities.Data;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests.LockIn;

/// <summary>
/// Variants of <see cref="Standard"/> for the value-per-row column rule (spec #311 §7): the read column rule on
/// <c>Secret</c> is replaced by one that holds on some rows only, or joined by a deny rule.
/// </summary>
public sealed partial class LockInTenant
{
    /// <summary><c>secret-read</c> holds on rows whose Status is Live, for every caller (Conditional, E3/E5/E11).</summary>
    public static LockInTenant WithLiveScopedSecret =>
        WithSecretRead(Group(PolicyLogicalOperator.AND,
            Rule(ConditionSource.SCHEMA_FIELD, "Status", PolicyOperator.EQUAL, staticValue: "Live")));

    /// <summary>
    /// <c>secret-read</c> has the <c>read-owner</c> row rule's group: a caller who reaches rows only as their owner
    /// reads Secret on every one of them (fast path A', E4); the admin does not own them all (Conditional, E6).
    /// </summary>
    public static LockInTenant WithOwnerScopedSecret =>
        WithSecretRead(Group(PolicyLogicalOperator.AND,
            Rule(ConditionSource.AUTH, "userid", PolicyOperator.EQUAL, ConditionSource.SCHEMA_FIELD, rightOperand: "Owner")));

    /// <summary>The standard tenant plus a read column deny rule on Secret for Draft rows (309-D4, E7).</summary>
    public static LockInTenant WithDraftDenySecret
    {
        get
        {
            var tenant = Standard;
            var deny = Draft(PolicyType.CLS, PolicyOperation.READ, ["Secret"],
                Group(PolicyLogicalOperator.AND, Rule(ConditionSource.SCHEMA_FIELD, "Status", PolicyOperator.EQUAL, staticValue: "Draft")),
                "secret-read-deny-draft");
            deny.IsAllowPolicy = false;
            tenant.Policies.Add(deny);
            return tenant;
        }
    }

    /// <summary>
    /// The standard tenant plus edit and delete row rules for role <c>editor</c> on every row, with no read column rule
    /// for it: an editor may change rows whose Secret they cannot read (spec #311 C3, the HRM "Update - Permission" shape).
    /// </summary>
    public static LockInTenant WithEditOnlyCaller
    {
        get
        {
            var tenant = Standard;
            var editor = Group(PolicyLogicalOperator.AND, Rule(ConditionSource.AUTH, "roles", PolicyOperator.CONTAIN, staticValue: "editor"));
            tenant.Policies.Add(Draft(PolicyType.RLS, PolicyOperation.EDIT, [], editor, "edit-editor"));
            tenant.Policies.Add(Draft(PolicyType.RLS, PolicyOperation.DELETE, [], editor, "delete-editor"));
            return tenant;
        }
    }

    private static LockInTenant WithSecretRead(PolicyRuleGroup group)
    {
        var tenant = Standard;
        tenant.Policies.Single(p => p.PolicyName == "secret-read").RuleGroup = group;
        return tenant;
    }
}
