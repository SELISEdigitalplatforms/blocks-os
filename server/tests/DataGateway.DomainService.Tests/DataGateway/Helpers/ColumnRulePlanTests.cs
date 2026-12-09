using Blocks.Genesis.DataAccess;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.DataAccess.Lookups;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Conversion;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using FluentAssertions;
using MongoDB.Bson;
using static DataGateway.DomainService.Tests.TestSupport;
using SortDirection = DataGateway.DomainService.Models.SortDirection;

namespace DataGateway.DomainService.Tests.Helpers;

/// <summary>
/// The column-rule plan of spec #311 (§6.1-§6.3): the status of each where / order path (Untouched, Fast A, Fast A',
/// Hidden, Conditional, Refused), the visibility filter V, and the leaf rewrite the where converter applies; and the
/// sort plan of spec #312 (§6.1, §6.2): the computed sort keys and the aggregation pipeline.
/// </summary>
public class ColumnRulePlanTests
{
    private const string SecretRefusal = "Field 'Secret' cannot be used in 'where' or 'order': a column access rule protects it.";

    private static readonly AccessPrincipal U1 = Caller("u1");
    private static readonly AccessPrincipal U1Admin = Caller("u1", "admin");
    private static readonly AccessPrincipal Root =
        new("root", "root@test", "tenant-1", "org-1", [], [], IsAuthenticated: true, IsRootTenant: true) { HasContext = true };

    private static AccessPrincipal Caller(string userId, params string[] roles) =>
        new(userId, userId + "@test", "tenant-1", "org-1", roles, [], IsAuthenticated: true, IsRootTenant: false) { HasContext = true };

    private static PolicyRuleGroup AdminOnly() =>
        Group(PolicyLogicalOperator.AND, Rule(ConditionSource.AUTH, "roles", PolicyOperator.CONTAIN, staticValue: "admin"));

    private static PolicyRuleGroup OwnerOnly() =>
        Group(PolicyLogicalOperator.AND, Rule(ConditionSource.AUTH, "userid", PolicyOperator.EQUAL, ConditionSource.SCHEMA_FIELD, rightOperand: "Owner"));

    private static PolicyRuleGroup LiveOnly() =>
        Group(PolicyLogicalOperator.AND, Rule(ConditionSource.SCHEMA_FIELD, "Status", PolicyOperator.EQUAL, staticValue: "Live"));

    private static DataAccessPolicy ClsRead(string[] fields, PolicyRuleGroup group, string name, bool allow = true) =>
        Policy(PolicyType.CLS, PolicyOperation.READ, fields, group, isAllow: allow, priority: 1, name: name);

    private static DataAccessPolicy Rls(PolicyOperation operation, PolicyRuleGroup group, string name) =>
        Policy(PolicyType.RLS, operation, [], group, priority: 1, name: name);

    /// <summary>
    /// Product (read, edit and delete Custom; row rules "admin sees all, others their own rows" for each) with a
    /// Custom-level <c>Secret</c>, a DTO <c>Billing</c> and a Custom-level GeoJson <c>Location</c>. The read column
    /// rules are <paramref name="columnRules"/>.
    /// </summary>
    private static EntityModel Product(params DataAccessPolicy[] columnRules)
    {
        var policies = new List<DataAccessPolicy>
        {
            Rls(PolicyOperation.READ, AdminOnly(), "read-admin"),
            Rls(PolicyOperation.READ, OwnerOnly(), "read-owner"),
            Rls(PolicyOperation.EDIT, AdminOnly(), "edit-admin"),
            Rls(PolicyOperation.EDIT, OwnerOnly(), "edit-owner"),
            Rls(PolicyOperation.DELETE, AdminOnly(), "delete-admin"),
        };
        policies.AddRange(columnRules);
        return new EntityModel(Schema(
            schemaName: "Product",
            collectionName: "Products",
            read: SchemaAccessLevel.Custom,
            edit: SchemaAccessLevel.Custom,
            delete: SchemaAccessLevel.Custom,
            fields:
            [
                Field("ItemId"),
                Field("Title", read: SchemaAccessLevel.Public),
                Field("Status", read: SchemaAccessLevel.Public),
                Field("Owner", read: SchemaAccessLevel.Public),
                Field("Secret", read: SchemaAccessLevel.Custom),
                Field("Location", "GeoJson", read: SchemaAccessLevel.Custom),
                Field("Billing", "Address", read: SchemaAccessLevel.Public,
                    children: [Field("City", read: SchemaAccessLevel.Custom), Field("Zip", read: SchemaAccessLevel.Custom)]),
            ],
            policies: policies), null);
    }

    private static EntityModel AdminSecret() => Product(ClsRead(["Secret"], AdminOnly(), "secret-read"));

    private static WhereNode Where(Dictionary<string, object?> root) => new(root);

    private static Dictionary<string, object?> Op(string op, object? value) => new() { [op] = value };

    private static WhereNode On(string field, string op, object? value) => Where(new() { [field] = Op(op, value) });

    private static ColumnRulePlan Plan(EntityModel entity, AccessPrincipal caller, WhereNode? where, IReadOnlyList<OrderItem>? order = null,
        PolicyOperation operation = PolicyOperation.READ) =>
        ColumnRuleGuard.Plan(Resolver(), caller, entity, where, order, operation);

    private static BsonDocument Filter(PolicyRuleGroup group, AccessPrincipal caller) =>
        Policy(PolicyType.CLS, PolicyOperation.READ, [], group).EvaluatePolicy(caller).DataFilter;

    // ---- statuses (§6.1, §6.2) ----

    [Fact]
    public void TokenOnlyRuleThatHolds_IsFastPathA()
    {
        Plan(AdminSecret(), U1Admin, On("Secret", "eq", "x")).StatusOf("Secret").Should().Be(ColumnRuleStatus.Fast);
    }

    [Fact]
    public void TokenOnlyRuleThatDoesNotHold_IsHidden()
    {
        var plan = Plan(AdminSecret(), U1, On("Secret", "eq", "x"));

        plan.StatusOf("Secret").Should().Be(ColumnRuleStatus.Hidden);
        plan.VisibilityOf("Secret").Should().BeNull();
    }

    [Fact]
    public void RowDependentRule_IsConditional_WithThePolicyFilterAsV()
    {
        var plan = Plan(Product(ClsRead(["Secret"], LiveOnly(), "secret-live")), U1, On("Secret", "eq", "x"));

        plan.StatusOf("Secret").Should().Be(ColumnRuleStatus.Conditional);
        plan.VisibilityOf("Secret").Should().Equal(Filter(LiveOnly(), U1));
    }

    [Fact]
    public void OwnerScoped_IsFastPathAPrime()
    {
        // 309-D3 (A'): u1 reaches rows only through read-owner, whose rule group is the column rule's: Secret is
        // readable on every row u1 can get.
        var plan = Plan(Product(ClsRead(["Secret"], OwnerOnly(), "secret-owner")), U1, On("Secret", "eq", "x"),
            [new OrderItem("Secret", SortDirection.DESC)]);

        plan.StatusOf("Secret").Should().Be(ColumnRuleStatus.Fast);
        plan.RefusedPath.Should().BeNull();
    }

    [Fact]
    public void OwnerScoped_Admin_IsConditional()
    {
        // The admin also reaches rows through read-admin, which the column rule does not repeat (E6).
        var plan = Plan(Product(ClsRead(["Secret"], OwnerOnly(), "secret-owner")), U1Admin, On("Secret", "eq", "x"));

        plan.StatusOf("Secret").Should().Be(ColumnRuleStatus.Conditional);
        plan.VisibilityOf("Secret").Should().Equal(Filter(OwnerOnly(), U1Admin));
    }

    [Fact]
    public void APrime_IgnoresRuleOrderAndNames_ButNotTheRules()
    {
        var twoRules = Group(PolicyLogicalOperator.AND,
            Rule(ConditionSource.AUTH, "userid", PolicyOperator.EQUAL, ConditionSource.SCHEMA_FIELD, rightOperand: "Owner"),
            Rule(ConditionSource.SCHEMA_FIELD, "Status", PolicyOperator.EQUAL, staticValue: "Live"));
        var reversed = Group(PolicyLogicalOperator.AND, twoRules.Rules[1], twoRules.Rules[0]);
        var otherValue = Group(PolicyLogicalOperator.AND, twoRules.Rules[0],
            Rule(ConditionSource.SCHEMA_FIELD, "Status", PolicyOperator.EQUAL, staticValue: "Draft"));
        var otherOperator = Group(PolicyLogicalOperator.OR, twoRules.Rules[0], twoRules.Rules[1]);

        ColumnRuleStatus StatusWith(PolicyRuleGroup columnGroup)
        {
            var entity = Product(ClsRead(["Secret"], columnGroup, "a-name-that-does-not-count"));
            entity.Schema.Policies.RemoveAll(p => p.PolicyName == "read-owner");
            entity.Schema.Policies.Add(Rls(PolicyOperation.READ, twoRules, "read-owner-live"));
            return Plan(entity, U1, On("Secret", "eq", "x")).StatusOf("Secret");
        }

        StatusWith(reversed).Should().Be(ColumnRuleStatus.Fast);
        StatusWith(otherValue).Should().Be(ColumnRuleStatus.Conditional);
        StatusWith(otherOperator).Should().Be(ColumnRuleStatus.Conditional);
    }

    [Fact]
    public void RuleGroupIdentity_TellsStaticValueTypesAndReferencesApart()
    {
        PolicyRuleGroup WithValue(object value) =>
            Group(PolicyLogicalOperator.AND, Rule(ConditionSource.SCHEMA_FIELD, "Stock", PolicyOperator.EQUAL, staticValue: value));
        PolicyRuleGroup WithReference(string schemaName) => Group(PolicyLogicalOperator.AND, new PolicyRule
        {
            LeftSource = ConditionSource.SCHEMA_FIELD, LeftOperand = "Owner", Operator = PolicyOperator.EXISTS_IN,
            Reference = new PolicyReference { SchemaName = schemaName, FieldName = "ItemId" },
        });

        RuleGroupIdentity.Of(WithValue("1")).Should().NotBe(RuleGroupIdentity.Of(WithValue(1)));
        RuleGroupIdentity.Of(WithValue(1)).Should().Be(RuleGroupIdentity.Of(WithValue(1)));
        RuleGroupIdentity.Of(WithReference("Team")).Should().NotBe(RuleGroupIdentity.Of(WithReference("Group")));
        RuleGroupIdentity.Of(WithReference("Team")).Should().Be(RuleGroupIdentity.Of(WithReference("Team")));
    }

    [Fact]
    public void LeafOnAPathThePlanDidNotSee_FailsClosed()
    {
        // Review: the converter matches field names ignoring case, the plan by exact name. A leaf it reaches that the
        // plan never saw is refused rather than judged on the stored value.
        var plan = Plan(Product(ClsRead(["Secret"], LiveOnly(), "secret-live")), U1, On("Secret", "eq", "x"));

        plan.LeafRewrite!("secret", new BsonDocument("secret", new BsonDocument("$eq", "x")))
            .Should().Equal(BsonDocument.Parse("""{ "_id": { "$exists": false } }"""));
        plan.RefusedPath.Should().Be("secret");
        FluentActions.Invoking(plan.ThrowIfRefused).Should().Throw<GatewayException>();
    }

    [Fact]
    public void APrime_NeedsTheCustomLevelForTheOperation()
    {
        var entity = Product(ClsRead(["Secret"], OwnerOnly(), "secret-owner"));
        entity.Schema.ReadAccessLevel = SchemaAccessLevel.User;

        Plan(entity, U1, On("Secret", "eq", "x")).StatusOf("Secret").Should().Be(ColumnRuleStatus.Conditional);
    }

    [Fact]
    public void APrime_ForAMutation_ComparesTheOperationsOwnRowRules()
    {
        // 309-D6 / A11: edit has the same owner rule as the column rule; delete only the admin one.
        var entity = Product(ClsRead(["Secret"], OwnerOnly(), "secret-owner"));
        var where = On("Secret", "eq", "x");

        Plan(entity, U1, where, operation: PolicyOperation.EDIT).StatusOf("Secret").Should().Be(ColumnRuleStatus.Fast);
        Plan(entity, U1, where, operation: PolicyOperation.DELETE).StatusOf("Secret").Should().Be(ColumnRuleStatus.Conditional);
    }

    [Fact]
    public void DenyThatHolds_Hides_DenyThatDoesNot_ChangesNothing()
    {
        var denyAdmin = ClsRead(["Secret"], AdminOnly(), "deny-admin", allow: false);
        var denyOther = ClsRead(["Secret"], Group(PolicyLogicalOperator.AND,
            Rule(ConditionSource.AUTH, "roles", PolicyOperator.CONTAIN, staticValue: "guest")), "deny-guest", allow: false);

        Plan(Product(ClsRead(["Secret"], AdminOnly(), "secret-read"), denyAdmin), U1Admin, On("Secret", "eq", "x"))
            .StatusOf("Secret").Should().Be(ColumnRuleStatus.Hidden);
        Plan(Product(ClsRead(["Secret"], AdminOnly(), "secret-read"), denyOther), U1Admin, On("Secret", "eq", "x"))
            .StatusOf("Secret").Should().Be(ColumnRuleStatus.Fast);
    }

    [Fact]
    public void RowDependentDeny_IsConditional_WithNorInV()
    {
        var denyDraft = ClsRead(["Secret"], Group(PolicyLogicalOperator.AND,
            Rule(ConditionSource.SCHEMA_FIELD, "Status", PolicyOperator.EQUAL, staticValue: "Draft")), "deny-draft", allow: false);

        var plan = Plan(Product(ClsRead(["Secret"], AdminOnly(), "secret-read"), denyDraft), U1Admin, On("Secret", "eq", "x"));

        plan.StatusOf("Secret").Should().Be(ColumnRuleStatus.Conditional);
        plan.VisibilityOf("Secret").Should().Equal(new BsonDocument("$nor", new BsonArray { Filter(denyDraft.RuleGroup, U1Admin) }));
    }

    [Fact]
    public void DtoPrefix_APolicyOnTheWholeDtoOnly_HidesItsFieldsFromEveryone()
    {
        // C11 (A4): the masker nulls Billing.City for every caller when a policy names only the whole DTO Billing
        // (RowPathMatchesSchemaPath("Billing", "Billing.City") is false), so the filter counts it as null too.
        var entity = Product(ClsRead(["Billing"], AdminOnly(), "billing-read"));
        var where = Where(new() { ["Billing"] = new Dictionary<string, object?> { ["City"] = Op("eq", "Bern") } });

        Plan(entity, U1, where).StatusOf("Billing.City").Should().Be(ColumnRuleStatus.Hidden);
        Plan(entity, U1Admin, where).StatusOf("Billing.City").Should().Be(ColumnRuleStatus.Hidden);
    }

    [Fact]
    public void DtoPrefix_EveryDirectlyProtectedPrefixCounts()
    {
        // Q(Billing.City) = {Billing, Billing.City}: Billing passes for the admin (token rule) and for anyone with a
        // readable field beneath it; Billing.City only on Live rows.
        var entity = Product(ClsRead(["Billing"], AdminOnly(), "billing-read"), ClsRead(["Billing.City"], LiveOnly(), "city-live"));
        var where = Where(new() { ["Billing"] = new Dictionary<string, object?> { ["City"] = Op("eq", "Bern") } });

        var admin = Plan(entity, U1Admin, where);
        admin.StatusOf("Billing.City").Should().Be(ColumnRuleStatus.Conditional);
        admin.VisibilityOf("Billing.City").Should().Equal(Filter(LiveOnly(), U1Admin));
        Plan(entity, U1, where).StatusOf("Billing.City").Should().Be(ColumnRuleStatus.Conditional);
    }

    [Fact]
    public void WholeDtoWithAProtectedFieldBeneath_IsRefused()
    {
        // A13: an order on a whole DTO whose field a column rule protects.
        var entity = Product(ClsRead(["Billing.Zip"], AdminOnly(), "zip-read"));

        var plan = Plan(entity, U1Admin, null, [new OrderItem("Billing", SortDirection.ASC)]);

        plan.StatusOf("Billing").Should().Be(ColumnRuleStatus.Refused);
    }

    [Fact]
    public void MaskedPathsAreRefusedAsBefore()
    {
        // C7: Location is Custom-level with no column rule, so the masker hides it without a policy.
        var plan = Plan(AdminSecret(), U1Admin, On("Location", "eq", "x"));

        plan.StatusOf("Location").Should().Be(ColumnRuleStatus.Refused);
        plan.RefusedPath.Should().Be("Location");
    }

    [Fact]
    public void ItemIdAndUnprotectedFields_AreUntouched()
    {
        var plan = Plan(AdminSecret(), U1, Where(new() { ["ItemId"] = Op("eq", "p1"), ["Title"] = Op("eq", "a") }));

        plan.StatusOf("ItemId").Should().Be(ColumnRuleStatus.Untouched);
        plan.StatusOf("Title").Should().Be(ColumnRuleStatus.Untouched);
        plan.LeafRewrite.Should().BeNull();
    }

    // ---- the sort plan of spec #312 (§6.1) ----

    [Fact]
    public void OrderOffTheFastPath_SortsOnAComputedKey_OnTheFastPath_OnTheField()
    {
        // H12 (spec #312, was spec #311 §6.1 step 6): Hidden sorts on null, Conditional on the value where V holds.
        IReadOnlyList<OrderItem> order = [new OrderItem("Secret", SortDirection.ASC)];

        var hidden = Plan(AdminSecret(), U1, null, order);
        var conditional = Plan(Product(ClsRead(["Secret"], LiveOnly(), "secret-live")), U1Admin, null, order);
        var fast = Plan(AdminSecret(), U1Admin, null, order);

        hidden.StatusOf("Secret").Should().Be(ColumnRuleStatus.Hidden);
        hidden.SortKeyOf("Secret").Should().Be(BsonDocument.Parse("""{ $literal: null }"""));
        conditional.StatusOf("Secret").Should().Be(ColumnRuleStatus.Conditional);
        conditional.SortKeyOf("Secret").Should().Be(new BsonDocument("$cond", new BsonArray
        {
            VisibilityExpressionTranslator.Translate(Filter(LiveOnly(), U1Admin))!, "$Secret", BsonNull.Value,
        }));
        fast.StatusOf("Secret").Should().Be(ColumnRuleStatus.Fast);
        fast.SortKeyOf("Secret").Should().BeNull();
        new[] { hidden, conditional, fast }.Should().OnlyContain(plan => plan.RefusedPath == null);
    }

    [Fact]
    public void WhereOnlyPaths_GetNoSortKey()
    {
        var plan = Plan(Product(ClsRead(["Secret"], LiveOnly(), "secret-live")), U1, On("Secret", "eq", "x"),
            [new OrderItem("Title", SortDirection.ASC)]);

        plan.SortKeyOf("Secret").Should().BeNull();
        plan.SortKeyOf("Title").Should().BeNull();
        plan.SortPipeline(new BsonDocument(), new BsonDocument("Title", 1), null, 0, 10).Should().BeNull();
    }

    [Fact]
    public void OrderOffTheFastPath_WithAnUntranslatableV_IsRefusedWithTodaysMessage()
    {
        // C3 (§6.3): a rule whose filter the sort cannot reproduce (here a $regex on a number) keeps the refusal.
        var regexOnNumber = Group(PolicyLogicalOperator.AND, Rule(ConditionSource.SCHEMA_FIELD, "Title", PolicyOperator.CONTAIN, staticValue: 100.0));
        var entity = Product(ClsRead(["Secret"], regexOnNumber, "secret-odd"));

        var plan = Plan(entity, U1Admin, null, [new OrderItem("Secret", SortDirection.DESC)]);
        var act = () => ColumnRuleGuard.Check(Resolver(), U1Admin, entity, null, [new OrderItem("Secret", SortDirection.DESC)], PolicyOperation.READ);

        plan.StatusOf("Secret").Should().Be(ColumnRuleStatus.Refused);
        plan.SortKeyOf("Secret").Should().BeNull();
        act.Should().Throw<GatewayException>().Where(e => e.Code == "FORBIDDEN" && e.Message == SecretRefusal);
        // A where alone on the same path is SPEC1's business: not refused by the translator.
        Plan(entity, U1Admin, On("Secret", "eq", "x")).StatusOf("Secret").Should().Be(ColumnRuleStatus.Conditional);
    }

    [Fact]
    public void OrderOffTheFastPath_WhereVCanMatchAMissingValue_IsRefusedWithTodaysMessage()
    {
        // C1 (309-D4, story #325): "Owner NOT_EQUAL caller" gives V { Owner: { $ne: "u1" } }, which also matches rows
        // with no Owner, where the masker hides Secret. Sorting on V there would move rows by a hidden value.
        var notOwner = Group(PolicyLogicalOperator.AND,
            Rule(ConditionSource.SCHEMA_FIELD, "Owner", PolicyOperator.NOT_EQUAL, ConditionSource.AUTH, rightOperand: "userid"));
        var entity = Product(ClsRead(["Secret"], notOwner, "secret-not-owner"));
        IReadOnlyList<OrderItem> order = [new OrderItem("Secret", SortDirection.ASC)];

        var plan = Plan(entity, U1Admin, null, order);
        var act = () => ColumnRuleGuard.Check(Resolver(), U1Admin, entity, null, order, PolicyOperation.READ);

        plan.StatusOf("Secret").Should().Be(ColumnRuleStatus.Refused);
        plan.SortKeyOf("Secret").Should().BeNull();
        act.Should().Throw<GatewayException>().Where(e => e.Code == "FORBIDDEN" && e.Message == SecretRefusal);
        // A deny only narrows V (the masker does not apply it), so a null test inside a deny does not refuse the order.
        var denyNotOwner = Product(ClsRead(["Secret"], LiveOnly(), "secret-live"), ClsRead(["Secret"], notOwner, "deny-not-owner", allow: false));
        Plan(denyNotOwner, U1Admin, null, order).StatusOf("Secret").Should().Be(ColumnRuleStatus.Conditional);
    }

    [Fact]
    public void OrderOffTheFastPath_WithARuleThatCannotBeEvaluated_IsRefused()
    {
        // C12 (SPEC1 A9): an unresolved lookup in a deny fails closed for an order too.
        var lookup = new PolicyRule
        {
            LeftSource = ConditionSource.SCHEMA_FIELD, LeftOperand = "Owner", Operator = PolicyOperator.EXISTS_IN,
            Reference = new PolicyReference { SchemaName = "Blocked", FieldName = "ItemId" },
        };
        var entity = Product(ClsRead(["Secret"], LiveOnly(), "secret-live"),
            ClsRead(["Secret"], Group(PolicyLogicalOperator.AND, lookup), "deny-blocked", allow: false));

        var act = () => ColumnRuleGuard.Check(Resolver(), U1Admin, entity, null, [new OrderItem("Secret", SortDirection.ASC)], PolicyOperation.READ);

        act.Should().Throw<GatewayException>().Where(e => e.Code == "FORBIDDEN" && e.Message == SecretRefusal);
    }

    [Fact]
    public void Check_TheConvertersErrorStillWinsOverTheSortRefusal()
    {
        // C11 (SPEC1 C12): with an untranslatable order and an unknown where field, the dry conversion leaves the
        // converter's error to the engine; the refusal is thrown only when nothing else failed.
        var regexOnNumber = Group(PolicyLogicalOperator.AND, Rule(ConditionSource.SCHEMA_FIELD, "Title", PolicyOperator.CONTAIN, staticValue: 100.0));
        var entity = Product(ClsRead(["Secret"], regexOnNumber, "secret-odd"));
        var where = Where(new() { ["Nope"] = Op("eq", "y") });

        var plan = Plan(entity, U1Admin, where, [new OrderItem("Secret", SortDirection.DESC)]);
        var convert = () => WhereToMongoFilterConverter.Convert(where, entity.Schema, plan.LeafRewrite);

        convert.Should().Throw<ArgumentException>();
        plan.RefusedPath.Should().Be("Secret");
    }

    // ---- the pipeline (§6.2) ----

    private static ColumnRulePlan SortPlan()
    {
        var plan = Plan(Product(ClsRead(["Secret"], LiveOnly(), "secret-live")), U1Admin, null,
            [new OrderItem("Title", SortDirection.ASC), new OrderItem("Secret", SortDirection.DESC)]);
        plan.StatusOf("Secret").Should().Be(ColumnRuleStatus.Conditional);
        return plan;
    }

    [Fact]
    public void Pipeline_MatchFirst_KeysInSequence_IdTiebreak()
    {
        var filter = BsonDocument.Parse("""{ Owner: "u1" }""");

        var pipeline = SortPlan().SortPipeline(filter, BsonDocument.Parse("""{ Title: 1, Secret: -1 }"""), BsonDocument.Parse("""{ Title: 1 }"""), 20, 10)!;

        pipeline.Select(stage => stage.GetElement(0).Name).Should().Equal("$match", "$addFields", "$sort", "$skip", "$limit", "$project");
        pipeline[0]["$match"].Should().BeSameAs(filter);
        pipeline[1]["$addFields"].AsBsonDocument.Names.Should().Equal("__sk1");
        pipeline[2]["$sort"].Should().Be(BsonDocument.Parse("""{ Title: 1, __sk1: -1, _id: 1 }"""));
        pipeline[3]["$skip"].AsInt32.Should().Be(20);
        pipeline[4]["$limit"].AsInt32.Should().Be(10);
        pipeline[5]["$project"].Should().Be(BsonDocument.Parse("""{ Title: 1 }"""));
    }

    [Fact]
    public void Pipeline_KeepsAnIdKeyThatIsAlreadyThere()
    {
        var pipeline = SortPlan().SortPipeline(new BsonDocument(), BsonDocument.Parse("""{ Secret: 1, _id: -1 }"""), null, 0, 10)!;

        pipeline[2]["$sort"].Should().Be(BsonDocument.Parse("""{ __sk0: 1, _id: -1 }"""));
    }

    [Theory]
    [InlineData("""{ "Title": 1 }""", """{ "Title": 1 }""")]
    [InlineData("""{ "_id": 1 }""", """{ "_id": 1 }""")]
    [InlineData("""{ "_id": 0, "Title": true }""", """{ "_id": 0, "Title": true }""")]
    [InlineData("""{ "Secret": 0 }""", """{ "Secret": 0, "__sk1": 0 }""")]
    [InlineData("""{ "_id": 0 }""", """{ "_id": 0, "__sk1": 0 }""")]
    [InlineData("""{ "Secret": false }""", """{ "Secret": false, "__sk1": 0 }""")]
    [InlineData("{}", """{ "__sk1": 0 }""")]
    [InlineData(null, """{ "__sk1": 0 }""")]
    public void Pipeline_ProjectionLeavesTheKeysOut(string? projection, string expected)
    {
        // C6: an inclusion projection already leaves the keys out; an exclusion-only or empty one drops them.
        var read = projection is null ? null : BsonDocument.Parse(projection);

        var pipeline = SortPlan().SortPipeline(new BsonDocument(), BsonDocument.Parse("""{ Title: 1, Secret: -1 }"""), read, 0, 10)!;

        pipeline[5]["$project"].Should().Be(BsonDocument.Parse(expected));
        if (read is not null)
            read.Should().Equal(BsonDocument.Parse(projection!), "the read projection itself is not changed");
    }

    [Fact]
    public void Pipeline_IsNullWithoutASort()
    {
        SortPlan().SortPipeline(new BsonDocument(), null, null, 0, 10).Should().BeNull();
    }

    [Fact]
    public void Root_GetsAnEmptyPlan()
    {
        // H12 (249-D5): nothing is rewritten or refused for the root tenant.
        var plan = Plan(AdminSecret(), Root, On("Secret", "eq", "x"), [new OrderItem("Secret", SortDirection.ASC)]);

        plan.LeafRewrite.Should().BeNull();
        plan.RefusedPath.Should().BeNull();
        plan.StatusOf("Secret").Should().Be(ColumnRuleStatus.Untouched);
    }

    [Theory]
    [InlineData("eq", "s-one")]
    [InlineData("startsWith", "s-")]
    [InlineData("neq", "s-three")]
    public void Root_SameFilterAsBefore(string op, string value)
    {
        // H12: the root tenant's conversion is the plain one, byte for byte.
        var where = On("Secret", op, value);
        var schema = Product(ClsRead(["Secret"], LiveOnly(), "secret-live")).Schema;

        var plan = Plan(new EntityModel(schema, null), Root, where);

        WhereToMongoFilterConverter.Convert(where, schema, plan.LeafRewrite)!.ToBson()
            .Should().Equal(WhereToMongoFilterConverter.Convert(where, schema)!.ToBson());
    }

    [Fact]
    public void FailClosed_AnUnresolvedLookupInADeny_IsRefused()
    {
        // C6 (A9): the lookup step never resolves deny policies, so evaluating it throws; the path is refused with
        // today's message instead of answering ACCESS_CHECK_FAILED or a different filter.
        var lookup = new PolicyRule
        {
            LeftSource = ConditionSource.SCHEMA_FIELD, LeftOperand = "Owner", Operator = PolicyOperator.EXISTS_IN,
            Reference = new PolicyReference { SchemaName = "Blocked", FieldName = "ItemId" },
        };
        var entity = Product(ClsRead(["Secret"], AdminOnly(), "secret-read"),
            ClsRead(["Secret"], Group(PolicyLogicalOperator.AND, lookup), "deny-blocked", allow: false));

        var act = () => ColumnRuleGuard.Check(Resolver(), U1Admin, entity, On("Secret", "eq", "x"), null, PolicyOperation.READ);

        act.Should().Throw<GatewayException>().Where(e => e.Code == "FORBIDDEN" && e.Message == SecretRefusal);
    }

    [Fact]
    public void AResolvedLookupInAnAllow_IsAVisibilityFilter()
    {
        var lookup = new PolicyRule
        {
            LeftSource = ConditionSource.SCHEMA_FIELD, LeftOperand = "Owner", Operator = PolicyOperator.EXISTS_IN,
            Reference = new PolicyReference { SchemaName = "Team", FieldName = "ItemId" },
        }.WithResolution(LookupResolution.Of([new BsonString("u1"), new BsonString("u2")]));
        var entity = Product(ClsRead(["Secret"], Group(PolicyLogicalOperator.AND, lookup), "secret-team"));

        var plan = Plan(entity, U1Admin, On("Secret", "eq", "x"));

        plan.StatusOf("Secret").Should().Be(ColumnRuleStatus.Conditional);
        plan.VisibilityOf("Secret")!.ToString().Should().Contain("$in");
    }

    // ---- the leaf rewrite (§6.3) ----

    private static BsonDocument Condition(string op, object? value) =>
        WhereToMongoFilterConverter.Convert(On("Secret", op, value), Product().Schema)!;

    private static BsonDocument Rewritten(ColumnRulePlan plan, string op, object? value) =>
        plan.LeafRewrite!("Secret", Condition(op, value));

    [Fact]
    public void Hidden_ConditionThatDoesNotMatchNull_IsAlwaysFalse()
    {
        var plan = Plan(AdminSecret(), U1, On("Secret", "eq", "x"));

        Rewritten(plan, "eq", "s-one").Should().Equal(BsonDocument.Parse("""{ "_id": { "$exists": false } }"""));
        Rewritten(plan, "startsWith", "s-").Should().Equal(BsonDocument.Parse("""{ "_id": { "$exists": false } }"""));
    }

    [Fact]
    public void Hidden_ConditionThatMatchesNull_IsAlwaysTrue()
    {
        var plan = Plan(AdminSecret(), U1, On("Secret", "eq", "x"));

        Rewritten(plan, "in", new List<object?> { null }).Should().Equal(BsonDocument.Parse("""{ "_id": { "$exists": true } }"""));
        Rewritten(plan, "neq", "s-one").Should().Equal(BsonDocument.Parse("""{ "_id": { "$exists": true } }"""));
    }

    [Fact]
    public void Conditional_ConditionThatDoesNotMatchNull_IsVAndC()
    {
        var plan = Plan(Product(ClsRead(["Secret"], LiveOnly(), "secret-live")), U1, On("Secret", "eq", "x"));
        var v = plan.VisibilityOf("Secret")!;
        var c = Condition("eq", "s-three");

        plan.LeafRewrite!("Secret", c).Should().Equal(new BsonDocument("$and", new BsonArray { v, c }));
    }

    [Fact]
    public void Conditional_ConditionThatMatchesNull_IsVAndCOrNotV()
    {
        var plan = Plan(Product(ClsRead(["Secret"], LiveOnly(), "secret-live")), U1, On("Secret", "eq", "x"));
        var v = plan.VisibilityOf("Secret")!;
        var c = Condition("neq", "s-three");

        plan.LeafRewrite!("Secret", c).Should().Equal(new BsonDocument("$or", new BsonArray
        {
            new BsonDocument("$and", new BsonArray { v, c }),
            new BsonDocument("$nor", new BsonArray { v }),
        }));
    }

    [Theory]
    [InlineData("eq", "a", false)]
    [InlineData("neq", "a", true)]
    [InlineData("contains", "a", false)]
    [InlineData("startsWith", "a", false)]
    [InlineData("endsWith", "a", false)]
    public void MatchesNull_FollowsHowAHiddenValueLooks(string op, string value, bool matchesNull)
    {
        var plan = Plan(AdminSecret(), U1, On("Secret", "eq", "x"));

        Rewritten(plan, op, value)["_id"]["$exists"].AsBoolean.Should().Be(matchesNull);
    }

    [Fact]
    public void MatchesNull_OnADtoPath_UsesTheNestedNull()
    {
        var entity = Product(ClsRead(["Billing.City"], AdminOnly(), "city-read"));
        var where = Where(new() { ["Billing"] = new Dictionary<string, object?> { ["City"] = Op("in", new List<object?> { null }) } });
        var plan = Plan(entity, U1, where);

        var converted = WhereToMongoFilterConverter.Convert(where, entity.Schema, plan.LeafRewrite)!;

        converted.Should().Equal(BsonDocument.Parse("""{ "_id": { "$exists": true } }"""));
    }

    [Fact]
    public void EveryEmittedClause_HasOneElement_EvenWhenThePolicyFilterHasMore()
    {
        // The converter flattens a DTO's $and by each clause's first element (WhereToMongoFilterConverter :113-116).
        var twoFields = Group(PolicyLogicalOperator.AND,
            Rule(ConditionSource.SCHEMA_FIELD, "Status", PolicyOperator.EQUAL, staticValue: "Live"),
            Rule(ConditionSource.SCHEMA_FIELD, "Title", PolicyOperator.EQUAL, staticValue: "a"));
        var entity = Product(ClsRead(["Billing.City"], twoFields, "city-live"));
        var where = Where(new() { ["Billing"] = new Dictionary<string, object?> { ["City"] = Op("eq", "Bern"), ["Zip"] = Op("neq", "1") } });

        var plan = Plan(entity, U1, where);
        var converted = WhereToMongoFilterConverter.Convert(where, entity.Schema, plan.LeafRewrite)!;

        plan.VisibilityOf("Billing.City")!.ElementCount.Should().Be(1);
        // The Billing.Zip leaf is Custom-level with no column rule: refused, but still one element.
        converted["$and"].AsBsonArray.Should().HaveCount(2).And.OnlyContain(clause => clause.AsBsonDocument.ElementCount == 1);
    }

    [Fact]
    public void HiddenOnlyWhere_NeverConvertsToAnEmptyFilter()
    {
        // C10 (A5): an empty conversion would fall back to the legacy JSON filter.
        var where = On("Secret", "eq", "s-one");
        var plan = Plan(AdminSecret(), U1, where);

        var converted = WhereToMongoFilterConverter.Convert(where, AdminSecret().Schema, plan.LeafRewrite);

        converted.Should().NotBeNull();
        converted!.ElementCount.Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FastAndUntouched_ConvertByteForByteAsBefore(bool fast)
    {
        // C9 / P2: no $and wrapper, no V.
        var where = Where(new()
        {
            ["Title"] = Op("eq", "a"),
            ["or"] = new List<object?> { new Dictionary<string, object?> { ["Secret"] = Op("startsWith", "s-") } },
        });
        var entity = AdminSecret();

        var plan = Plan(entity, fast ? U1Admin : Root, where);

        plan.LeafRewrite.Should().BeNull();
        WhereToMongoFilterConverter.Convert(where, entity.Schema, plan.LeafRewrite)!.ToBson()
            .Should().Equal(WhereToMongoFilterConverter.Convert(where, entity.Schema)!.ToBson());
    }

    // ---- untestable leaf (C5) ----

    private static Dictionary<string, object?> Near() => new()
    {
        ["geometry"] = new Dictionary<string, object?> { ["type"] = "Point", ["coordinates"] = new List<object?> { 8.54, 47.37 } },
        ["maxDistanceMeters"] = 5000.0,
    };

    [Fact]
    public void GeospatialConditionOnAConditionalPath_IsRefused_OnAFastPath_RunsAsBefore()
    {
        var where = On("Location", "near", Near());
        var conditional = Product(ClsRead(["Location"], LiveOnly(), "location-live"));
        var fast = Product(ClsRead(["Location"], AdminOnly(), "location-read"));

        var onConditional = () => ColumnRuleGuard.Check(Resolver(), U1, conditional, where, null, PolicyOperation.READ);
        var onFast = () => ColumnRuleGuard.Check(Resolver(), U1Admin, fast, where, null, PolicyOperation.READ);

        onConditional.Should().Throw<GatewayException>().Where(e =>
            e.Code == "FORBIDDEN" && e.Message == "Field 'Location' cannot be used in 'where' or 'order': a column access rule protects it.");
        onFast.Should().NotThrow();
        var fastPlan = Plan(fast, U1Admin, where);
        WhereToMongoFilterConverter.Convert(where, fast.Schema, fastPlan.LeafRewrite)!.ToBson()
            .Should().Equal(WhereToMongoFilterConverter.Convert(where, fast.Schema)!.ToBson());
    }

    [Fact]
    public void Check_KeepsTheConvertersOwnErrorForTheEngine()
    {
        // C12: an unknown field next to a hidden one; the dry conversion does not raise the converter's error here.
        var where = Where(new() { ["Secret"] = Op("eq", "x"), ["Nope"] = Op("eq", "y") });

        var act = () => ColumnRuleGuard.Check(Resolver(), U1, AdminSecret(), where, null, PolicyOperation.READ);

        act.Should().NotThrow();
    }
}
