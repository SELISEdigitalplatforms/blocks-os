using System.Diagnostics;
using Blocks.Genesis.DataAccess;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using DataGateway.DomainService.Schemas;
using DataGateway.DomainService.Tests.Infrastructure;
using FluentAssertions;
using Moq;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests.Helpers;

/// <summary>
/// The legacy raw-JSON arguments (<c>input.filter</c>, <c>input.sort</c>, a mutation's <c>filter</c>) cannot be walked
/// for field paths, so a caller that is not the root tenant may not send them on an entity that hides any field from
/// them, except the by-id filter the client SDK sends (spec #270 §6.2, rules 3-6).
/// </summary>
public class ColumnRuleGuardLegacyArgumentTests
{
    private const string Filter = ColumnRuleGuard.ListFilterArgument;
    private const string Sort = ColumnRuleGuard.ListSortArgument;

    private static readonly AccessPrincipal Caller =
        new("u1", "u1@test", "tenant-1", "org-1", ["admin"], [], IsAuthenticated: true, IsRootTenant: false);

    private static readonly AccessPrincipal AnonymousCaller =
        new(null, null, "tenant-1", null, [], [], IsAuthenticated: false, IsRootTenant: false);

    private static PolicyRuleGroup AdminOnly() =>
        Group(PolicyLogicalOperator.AND, Rule(ConditionSource.AUTH, "roles", PolicyOperator.CONTAIN, staticValue: "admin"));

    /// <summary>Trigger (a): a read column rule (admins only) on <c>Secret</c>, which has its own Custom read level.</summary>
    private static EntityModel WithColumnRule() =>
        new(Schema(
            fields: [Field("ItemId"), Field("Title"), Field("Secret", read: SchemaAccessLevel.Custom)],
            policies: [Policy(PolicyType.CLS, PolicyOperation.READ, ["Secret"], AdminOnly(), priority: 1, name: "secret-read")]),
            null);

    /// <summary>Nothing hidden: a Public entity whose fields inherit Public.</summary>
    private static EntityModel Unprotected() =>
        new(Schema(fields: [Field("ItemId"), Field("Title")]), null);

    private static void Check(
        EntityModel entity, string? filter, string? sort = null, AccessPrincipal? principal = null,
        IDataAccessPolicyResolutionService? resolver = null, string filterName = Filter)
        => ColumnRuleGuard.CheckLegacyArguments(resolver ?? Resolver(), principal ?? Caller, entity, (filterName, filter), (Sort, sort));

    private static string ExpectedMessage(string argument) =>
        $"Argument '{argument}' cannot be used on this entity: a column access rule protects some of its fields. Use 'where' and 'order' instead.";

    // ---- L1, L2: the by-id filter (H7) ----

    [Theory]
    [InlineData("""{"ItemId":"x"}""")]
    [InlineData("""{"_id":"x"}""")]
    [InlineData("""  { "ItemId" : "p1" }  """)]
    public void ByIdFilter_OnAProtectingEntity_IsAllowed(string filter)
    {
        var act = () => Check(WithColumnRule(), filter);

        act.Should().NotThrow();
    }

    // ---- L3-L8: any other filter (C6) ----

    [Theory]
    [InlineData("""{"ItemId":{"$eq":"x"}}""")]
    [InlineData("""{"ItemId":5}""")]
    [InlineData("""{"ItemId":"x","Secret":"y"}""")]
    [InlineData("""{"ItemId":"x","ItemId":"y"}""")]
    [InlineData("{ItemId:'x'}")]
    [InlineData("""{"ItemId":"x",}""")]
    [InlineData("""{"ItemId":"x"} // by id""")]
    [InlineData("""{"ItemId":""")]
    [InlineData("not json")]
    [InlineData("""{"$or":[{"Secret":"s-one"},{"Title":"a"}]}""")]
    [InlineData("""{"$expr":{"$gt":["$Secret","a"]}}""")]
    [InlineData("""{"_id":{"$oid":"5f0c0c0c0c0c0c0c0c0c0c0c"}}""")]
    [InlineData("""{"itemId":"x"}""")]
    [InlineData("""["ItemId","x"]""")]
    [InlineData("""{"Title":"a"}""")]
    public void AnyOtherFilter_OnAProtectingEntity_IsForbidden(string filter)
    {
        var act = () => Check(WithColumnRule(), filter);

        act.Should().Throw<GatewayException>()
            .Where(e => e.Code == GraphQlConstant.ForbiddenErrorCode && e.Message == ExpectedMessage(Filter));
    }

    [Fact]
    public void MutationFilter_IsNamedFilter()
    {
        var act = () => Check(WithColumnRule(), """{"ItemId":{"$eq":"p1"}}""", filterName: ColumnRuleGuard.MutationFilterArgument);

        act.Should().Throw<GatewayException>().Where(e => e.Message == ExpectedMessage("filter"));
    }

    // ---- L9: a sort is never the exception (C7) ----

    [Theory]
    [InlineData("""{"ItemId":1}""")]
    [InlineData("""{"Title":1}""")]
    [InlineData("""{"Secret":-1}""")]
    public void AnySort_OnAProtectingEntity_IsForbidden(string sort)
    {
        var act = () => Check(WithColumnRule(), filter: null, sort);

        act.Should().Throw<GatewayException>().Where(e => e.Code == "FORBIDDEN" && e.Message == ExpectedMessage(Sort));
    }

    [Fact]
    public void ByIdFilterWithASort_RefusesTheSort()
    {
        var act = () => Check(WithColumnRule(), """{"ItemId":"x"}""", """{"Title":1}""");

        act.Should().Throw<GatewayException>().Where(e => e.Message == ExpectedMessage(Sort));
    }

    // ---- L10, L10b: not supplied (H8, rule 4) ----

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("{}")]
    [InlineData(" {} ")]
    [InlineData("\t{}\n")]
    public void NotSupplied_IsIgnored_WithoutAResolverCall(string? value)
    {
        var resolver = new Mock<IDataAccessPolicyResolutionService>(MockBehavior.Strict);

        var act = () => Check(WithColumnRule(), value, value, resolver: resolver.Object);

        act.Should().NotThrow();
        resolver.VerifyNoOtherCalls();
    }

    [Fact]
    public void BracesWithASpaceInside_CountAsSupplied()
    {
        var asFilter = () => Check(WithColumnRule(), "{ }");
        var asSort = () => Check(WithColumnRule(), null, "{ }");

        asFilter.Should().Throw<GatewayException>().Where(e => e.Message == ExpectedMessage(Filter));
        asSort.Should().Throw<GatewayException>().Where(e => e.Message == ExpectedMessage(Sort));
    }

    // ---- L11-L14: each trigger on its own (C8) ----

    [Fact]
    public void TriggerA_AColumnRuleTheCallerPasses_StillRefuses()
    {
        // The admin can read Secret (C4); the filter is refused all the same.
        var act = () => Check(WithColumnRule(), """{"Title":"a"}""", principal: Caller);

        act.Should().Throw<GatewayException>().Where(e => e.Code == "FORBIDDEN");
    }

    [Fact]
    public void TriggerA_AColumnRuleOnAFieldWithoutItsOwnCustomLevel_Refuses()
    {
        // A policy on a DTO left at Inherited is a column rule of its own (only Inherited scalars get row-rule copies),
        // and nothing has its own Custom level or is masked, so only (a) holds.
        var entity = new EntityModel(Schema(
                fields: [Field("ItemId"), Field("Address", "Address", children: [Field("City")])],
                policies: [Policy(PolicyType.CLS, PolicyOperation.READ, ["Address"], AdminOnly(), priority: 1, name: "address-read")]),
            null);

        var act = () => Check(entity, """{"Address.City":"Bern"}""");

        act.Should().Throw<GatewayException>().Where(e => e.Code == "FORBIDDEN");
    }

    [Fact]
    public void TriggerB_ANestedFieldWithItsOwnCustomLevel_Refuses()
    {
        // No column policy anywhere and a Public entity: only (b) holds.
        var entity = new EntityModel(Schema(
                fields: [Field("ItemId"), Field("Contact", "Contact", children: [Field("Email"), Field("Phone", read: SchemaAccessLevel.Custom)])]),
            null);

        var act = () => Check(entity, """{"Contact.Email":"a@b.c"}""");

        act.Should().Throw<GatewayException>().Where(e => e.Code == "FORBIDDEN");
    }

    [Fact]
    public void TriggerC_AUserLevelField_RefusesAnAnonymousCallerOnly()
    {
        var entity = new EntityModel(Schema(fields: [Field("ItemId"), Field("Title"), Field("Email", read: SchemaAccessLevel.User)]), null);

        var anonymous = () => Check(entity, """{"Title":"a"}""", """{"Title":1}""", AnonymousCaller);
        var signedIn = () => Check(entity, """{"Title":"a"}""", """{"Title":1}""", Caller);

        anonymous.Should().Throw<GatewayException>().Where(e => e.Message == ExpectedMessage(Filter));
        signedIn.Should().NotThrow();
    }

    [Fact]
    public void TriggerC_ACustomReadEntityWithoutColumnPolicies_Refuses()
    {
        // The masker keeps only the id when a Custom-read entity has no column policy at all.
        var entity = new EntityModel(Schema(read: SchemaAccessLevel.Custom, fields: [Field("ItemId"), Field("Title")]), null);

        var act = () => Check(entity, """{"Title":"a"}""");

        act.Should().Throw<GatewayException>().Where(e => e.Code == "FORBIDDEN");
    }

    [Fact]
    public void RowRuleCopiesOnly_InheritedCustomLevel_IsAllowed()
    {
        // Read Custom with one row rule and only Inherited scalars: assembly gives each a copy of the row rule, which
        // is not a column rule (H9, example 10). An inherited Custom level alone does not trigger.
        try
        {
            BlocksTestContext.Set(tenantId: "tenant-1");
            const string schemaId = "schema-note";
            var rowRule = Policy(PolicyType.RLS, PolicyOperation.READ, [],
                Group(PolicyLogicalOperator.AND, Rule(ConditionSource.AUTH, "userid", PolicyOperator.EQUAL, ConditionSource.SCHEMA_FIELD, rightOperand: "Owner")),
                priority: 1, name: "read-owner");
            rowRule.ItemId = "policy-read-owner";
            rowRule.SchemaId = schemaId;
            var source = new SchemaSource
            {
                SchemaDefinitions =
                [
                    new SchemaDefinition
                    {
                        ItemId = schemaId, SchemaName = "Note", CollectionName = "Notes", SchemaType = SchemaType.Entity,
                        ReadAccessLevel = SchemaAccessLevel.Custom,
                        Fields =
                        [
                            new FieldDefinition { Name = "ItemId", Type = "String" },
                            new FieldDefinition { Name = "Title", Type = "String" },
                            new FieldDefinition { Name = "Owner", Type = "String" },
                        ],
                    },
                ],
                DataAccessPolicies = [rowRule],
            };
            var entity = new EntityModel(SchemaAssembler.Assemble(source).Single(), null);
            entity.Schema.Policies.Should().Contain(p => p.PolicyType == PolicyType.CLS && p.FieldNames.Contains("Title"));

            var act = () => Check(entity, """{"Title":"a"}""", """{"Title":1}""",
                new AccessPrincipal("u1", "u1@test", "tenant-1", "org-1", [], [], IsAuthenticated: true, IsRootTenant: false));

            act.Should().NotThrow();
        }
        finally
        {
            ClearContext();
        }
    }

    [Fact]
    public void UnprotectedEntity_KeepsTheLegacyArguments()
    {
        var act = () => Check(Unprotected(), """{"Title":{"$regex":"^a"}}""", """{"Title":1}""", AnonymousCaller);

        act.Should().NotThrow();
    }

    // ---- L15: the root tenant (H6) ----

    [Fact]
    public void RootTenant_IsExempt_WithoutAResolverCall()
    {
        var resolver = new Mock<IDataAccessPolicyResolutionService>(MockBehavior.Strict);
        var root = AnonymousCaller with { IsRootTenant = true };
        var everyTrigger = new EntityModel(Schema(
                read: SchemaAccessLevel.Custom,
                fields: [Field("ItemId"), Field("Secret", read: SchemaAccessLevel.Custom), Field("Email", read: SchemaAccessLevel.User)],
                policies: [Policy(PolicyType.CLS, PolicyOperation.READ, ["Secret"], AdminOnly(), priority: 1, name: "secret-read")]),
            null);

        var act = () => Check(everyTrigger, """{"Secret":"s-one"}""", """{"Secret":1}""", root, resolver.Object);

        act.Should().NotThrow();
        resolver.VerifyNoOtherCalls();
    }

    // ---- L16: both refused (C9) ----

    [Fact]
    public void FilterAndSortBothRefused_NamesTheFilter()
    {
        var act = () => Check(WithColumnRule(), """{"Secret":"s-one"}""", """{"Secret":1}""");

        act.Should().Throw<GatewayException>().Where(e => e.Message == ExpectedMessage(Filter));
    }

    // ---- L17: logging (H13) ----

    [Fact]
    public void Refusal_MarksTheOperationFailed_WithoutTheFilterValue()
    {
        using var activity = new Activity("request").Start();

        var act = () => Check(WithColumnRule(), """{"Secret":"s-very-secret"}""", """{"Title":-1}""");

        act.Should().Throw<GatewayException>();
        var operation = GatewayOperationActivity.GetOrCreate(activity);
        operation.FailureKind.Should().Be(GatewayFailureKind.Authorization);
        operation.FailureCode.Should().Be(GraphQlConstant.ForbiddenErrorCode);
        operation.FailureMessage.Should().Be(ExpectedMessage(Filter));
        operation.FailureMessage.Should().NotContain("s-very-secret").And.NotContain("Secret").And.NotContain("Title");
        operation.MongoQuery.Should().BeEmpty();
    }
}
