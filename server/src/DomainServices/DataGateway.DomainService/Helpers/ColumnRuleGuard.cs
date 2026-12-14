using System.Diagnostics;
using System.Text.Json;
using Blocks.Genesis.DataAccess;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Conversion;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Models.Constants;
using MongoDB.Bson;

namespace DataGateway.DomainService.Helpers;

/// <summary>
/// Decides how a <c>where</c> or <c>order</c> may use a field a read column rule covers (spec #311, 309-D2, which
/// replaced the blanket refusal of 249-D1): each row is judged with the value the caller sees on it, the real value
/// where the column rules let them read the field on that row and null where they hide it. <see cref="Plan"/> gives
/// each path a status (Untouched, Fast, Hidden, Conditional or Refused) and the where converter rewrites each
/// condition by it, so a filter, a count or a mutation filter never selects a row by a value the caller cannot read.
/// An <c>order</c> off the fast path sorts on a computed key, null where the caller cannot read the field (spec #312,
/// 309-D9). The root tenant, whose reads are never masked, is exempt. <c>select</c> is not refused: masked values are
/// masked per row by the engine.
///
/// Still refused, with today's FORBIDDEN code and message: a path the masker hides without any policy
/// (<see cref="MaskedPaths"/>: Custom-level fields no column policy covers, every field of a Custom-read entity with
/// no column policy at all, User-level fields for an anonymous caller); a whole DTO with a protected field beneath it;
/// an <c>order</c> off the fast path whose visibility filter the sort key cannot reproduce; a condition the rewrite
/// cannot test on null; a rule that cannot be evaluated.
///
/// One kind of read column policy is not a column rule of its own and does not protect a path: the copies of the
/// entity's row rules that schema assembly (<see cref="SchemaPolicyDerivation.SetFieldsPolicies"/>) gives every scalar field whose
/// read level is <c>Inherited</c> on a Custom-read entity. They mask a field exactly on the rows the row rules hide,
/// and the row rules already keep those rows out of every result and count. (Assembly replaces any column policy
/// written for an inherited scalar field with these copies, so such a field never has a column rule of its own.)
///
/// Shared by both transports: the engine plans every <c>where</c> / <c>order</c> before converting it and throws the
/// plan's refusal before its first repository call; REST also runs <see cref="Check(IDataAccessPolicyResolutionService, AccessPrincipal, EntityModel, WhereNode?, IReadOnlyList{OrderItem}?, PolicyOperation)"/>
/// in its own request steps. The raw-JSON legacy arguments, which cannot be walked, are checked by
/// <see cref="CheckLegacyArguments"/> (309-D5).
/// </summary>
public static class ColumnRuleGuard
{
    private const string And = "and";
    private const string Or = "or";
    private const string ItemIdField = "ItemId";
    private const string IdField = "_id";

    /// <summary>The name a list query's legacy filter argument has in a refusal.</summary>
    public const string ListFilterArgument = "input.filter";

    /// <summary>The name a list query's legacy sort argument has in a refusal.</summary>
    public const string ListSortArgument = "input.sort";

    /// <summary>The name a mutation's legacy filter argument has in a refusal.</summary>
    public const string MutationFilterArgument = "filter";

    /// <summary>
    /// The READ guard of a list query (kept for its direct callers): builds the plan, runs the where conversion with
    /// its leaf rewrite (which can refuse a condition it cannot test), and throws the first refusal.
    /// </summary>
    public static void Check(
        IDataAccessPolicyResolutionService resolver,
        AccessPrincipal principal,
        EntityModel entity,
        WhereNode? where,
        IReadOnlyList<OrderItem>? order) =>
        Check(resolver, principal, entity, where, order, PolicyOperation.READ);

    /// <summary>
    /// The guard as a transport's own request step runs it (REST, REST batch), before the engine plans the same
    /// request again (spec #311 A7): builds the plan for <paramref name="operation"/>, runs a dry where conversion
    /// with its leaf rewrite, and throws the first refusal at the point today's guard threw.
    /// </summary>
    public static void Check(
        IDataAccessPolicyResolutionService resolver,
        AccessPrincipal principal,
        EntityModel entity,
        WhereNode? where,
        IReadOnlyList<OrderItem>? order,
        PolicyOperation operation)
    {
        var plan = Plan(resolver, principal, entity, where, order, operation);
        if (where is not null && plan.LeafRewrite is { } rewrite)
        {
            try
            {
                WhereToMongoFilterConverter.Convert(where, entity.Schema, rewrite);
            }
            catch (ArgumentException)
            {
                // Not this step's error (an invalid where, InvalidWhereFilterException among them, or a value the
                // converter cannot take): the engine's conversion raises it with its own priority.
            }
        }
        plan.ThrowIfRefused();
    }

    /// <summary>
    /// Works out, for each <c>where</c> / <c>order</c> path, whether the caller may use it and how (spec #311 §6.1,
    /// 309-D2): each row is judged with the value the caller sees on it, the real value where the column rules let
    /// them read the field on that row and null where they do not. <paramref name="operation"/> is READ for a list,
    /// EDIT for update/updateMany and DELETE for delete/deleteMany; it picks the row rules the fast path compares
    /// against (309-D6). The column rules are always the READ ones. Never throws: refusals are recorded in the plan
    /// and thrown by <see cref="ColumnRulePlan.ThrowIfRefused"/>.
    /// </summary>
    public static ColumnRulePlan Plan(
        IDataAccessPolicyResolutionService resolver,
        AccessPrincipal principal,
        EntityModel entity,
        WhereNode? where,
        IReadOnlyList<OrderItem>? order,
        PolicyOperation operation)
    {
        // The masker leaves the root tenant's rows untouched (249-D5).
        if (principal.IsRootTenant || (where is null && order is not { Count: > 0 }))
            return ColumnRulePlan.Empty;

        var paths = PathsOf(entity, where, order);
        var plan = new ColumnRulePlan();
        if (paths.Count == 0)
            return plan;

        var request = new SchemaAccessRequest(principal, entity.Schema, PolicyOperation.READ);
        var policies = resolver.BuildReadProjection(request, paths.ToList()).ClsReadPolicies;
        var masked = MaskedPaths(principal, entity.Schema, policies);
        var orderPaths = (order ?? []).Select(item => item.Field).ToHashSet(StringComparer.Ordinal);
        var visibility = new ColumnVisibility(principal, entity.Schema, policies, operation);

        foreach (var path in paths)
        {
            var (status, filter) = StatusOf(path, entity, policies, masked, visibility);
            BsonValue? sortKey = null;
            if (orderPaths.Contains(path))
                (status, sortKey) = OrderStatusOf(path, status, filter, visibility);

            plan.Set(path, status, filter);
            if (sortKey is not null)
                plan.SetSortKey(path, sortKey);
        }
        return plan;
    }

    /// <summary>
    /// The status and sort key of an order path. An order off the fast path sorts on a computed key (spec #312,
    /// 309-D9); a V the key cannot reproduce exactly, or one that may say "readable" where the masker hides the
    /// value, keeps today's refusal.
    /// </summary>
    private static (ColumnRuleStatus Status, BsonValue? SortKey) OrderStatusOf(
        string path, ColumnRuleStatus status, BsonDocument? filter, ColumnVisibility visibility)
    {
        if (status is not (ColumnRuleStatus.Hidden or ColumnRuleStatus.Conditional))
            return (status, null);
        var sortKey = status == ColumnRuleStatus.Conditional && visibility.MayShowMoreThanTheMasker(path)
            ? null
            : SortKey(path, status, filter);
        return sortKey is null ? (ColumnRuleStatus.Refused, null) : (status, sortKey);
    }

    /// <summary>
    /// The sort key of an order path off the fast path (spec #312 §6.1): null on every row for a Hidden path; for a
    /// Conditional one, the stored value where V holds and null elsewhere, exactly as the masked response shows it.
    /// Null when V cannot be translated into an aggregation expression.
    /// </summary>
    internal static BsonValue? SortKey(string path, ColumnRuleStatus status, BsonDocument? visibility)
    {
        if (status == ColumnRuleStatus.Hidden)
            return new BsonDocument("$literal", BsonNull.Value);
        if (visibility is null || VisibilityExpressionTranslator.Translate(visibility) is not { } visible)
            return null;
        return new BsonDocument("$cond", new BsonArray { visible, "$" + path, BsonNull.Value });
    }

    /// <summary>The status of one where/order path, with V when it is Conditional (spec #311 §6.1).</summary>
    private static (ColumnRuleStatus Status, BsonDocument? Visibility) StatusOf(
        string path,
        EntityModel entity,
        IReadOnlyCollection<DataAccessPolicy> policies,
        (bool All, IReadOnlyCollection<string> Paths) masked,
        ColumnVisibility visibility)
    {
        // The id is stored as _id, which the masker never touches.
        if (path == ItemIdField)
            return (ColumnRuleStatus.Untouched, null);

        // A masked path at, above or (for a whole DTO) beneath the path: hidden without a policy.
        if (masked.All || masked.Paths.Any(maskedPath => IsAtOrUnder(path, maskedPath) || IsAtOrUnder(maskedPath, path)))
            return (ColumnRuleStatus.Refused, null);

        var protecting = policies.Where(policy => Protects(policy, path, entity)).ToList();
        if (protecting.Count == 0)
            return (ColumnRuleStatus.Untouched, null);

        // A whole DTO with a protected field beneath it (A13).
        if (protecting.Any(policy => policy.FieldNames.Any(name =>
                !string.IsNullOrEmpty(name) && !IsRowRuleCopyTarget(entity.Schema, name) && IsUnder(name, path))))
            return (ColumnRuleStatus.Refused, null);

        return visibility.Of(path);
    }

    /// <summary>
    /// Whether <paramref name="policy"/> is a column rule over <paramref name="path"/>: it names the path or a parent
    /// of it, or (for a path that is a whole DTO) a field beneath it, and that named field is not an inherited scalar
    /// (whose read policies are row-rule copies).
    /// </summary>
    internal static bool Protects(DataAccessPolicy policy, string path, EntityModel entity) =>
        policy.FieldNames.Any(name =>
            !string.IsNullOrEmpty(name)
            && !IsRowRuleCopyTarget(entity.Schema, name)
            && ((IsAtOrUnder(path, name) && ClsProjectionHelper.PolicyCoversAnyRequestedField(policy, [path]))
                || IsUnder(name, path)));

    /// <summary>
    /// What the row masker (<see cref="QueryClsRowMaskingHelper.MaskRowByClsPolicies"/>) masks for this caller apart
    /// from the policy-evaluated paths, by the same rules, so the guard refuses exactly what the masker could hide:
    /// <list type="bullet">
    /// <item>with no read column policy on a Custom-read entity, every field (<c>ApplyCustomSchemaMaskWhenNoCls</c>);</item>
    /// <item>with column policies, every path at the effective Custom read level that none of them covers
    /// (<c>MaskCustomFieldsWithNoPolicy</c>);</item>
    /// <item>for an anonymous caller, every path at the effective User read level (<c>MaskUserOnlyFieldsWhenUnauthenticated</c>).</item>
    /// </list>
    /// A masked path hides everything under it.
    /// </summary>
    internal static (bool All, IReadOnlyCollection<string> Paths) MaskedPaths(
        AccessPrincipal principal, SchemaDefinitionExtended schema, IReadOnlyCollection<DataAccessPolicy> clsReadPolicies)
    {
        if (clsReadPolicies.Count == 0 && schema.ReadAccessLevel == SchemaAccessLevel.Custom)
            return (true, []);

        var levels = QueryClsRowMaskingHelper.GetPathsWithEffectiveReadAccessLevel(schema);
        var masked = new HashSet<string>(StringComparer.Ordinal);
        var covered = clsReadPolicies.SelectMany(p => p.FieldNames).Distinct().ToHashSet();
        if (covered.Count > 0)
        {
            masked.UnionWith(levels
                .Where(t => t.EffectiveReadLevel == SchemaAccessLevel.Custom
                            && !DataAccessPolicyHelper.IsPathCoveredByClsFieldNames(t.Path, covered))
                .Select(t => t.Path));
        }
        if (!QueryClsRowMaskingHelper.IsRequestAuthenticated(principal))
        {
            masked.UnionWith(levels
                .Where(t => t.EffectiveReadLevel == SchemaAccessLevel.User)
                .Select(t => t.Path));
        }
        return (false, masked);
    }

    private static bool IsAtOrUnder(string path, string ancestor) =>
        path == ancestor || IsUnder(path, ancestor);

    private static bool IsUnder(string path, string ancestor) =>
        path.StartsWith(ancestor + ".", StringComparison.Ordinal);

    /// <summary>
    /// A scalar field left at the <c>Inherited</c> read level. Walked through <c>field.Fields</c> only, as schema
    /// derivation walks it. A path that does not resolve is not one, so a policy on it counts.
    /// </summary>
    private static bool IsRowRuleCopyTarget(SchemaDefinitionExtended schema, string fieldPath)
    {
        IList<FieldDefinitionResponse>? fields = schema.Fields;
        FieldDefinitionResponse? field = null;
        foreach (var segment in fieldPath.Split('.'))
        {
            field = fields is null ? null : Find(fields, segment);
            if (field is null)
                return false;
            fields = field.Fields;
        }
        return field is not null
            && SchemaTypeHelper.IsScalar(field.Type)
            && field.ReadAccessLevel == SchemaAccessLevel.Inherited;
    }

    /// <summary>
    /// The field paths a filter and a sort read: each condition's field (a DTO's fields as <c>Dto.Field</c>), through
    /// <c>and</c> / <c>or</c>, and each sort field. In the order first seen. DTO fields are walked through
    /// <c>field.Fields</c> only, as schema derivation and the masker walk them.
    /// </summary>
    internal static IReadOnlyCollection<string> PathsOf(EntityModel entity, WhereNode? where, IReadOnlyList<OrderItem>? order)
    {
        var paths = new List<string>();
        if (where is not null)
            CollectFilter(where.Root, entity.Schema.Fields, prefix: "", paths);
        foreach (var item in order ?? [])
            Add(paths, item.Field);
        return paths;
    }

    private static void CollectFilter(
        IReadOnlyDictionary<string, object?> filter,
        IList<FieldDefinitionResponse>? fields,
        string prefix,
        List<string> paths)
    {
        foreach (var (key, value) in filter)
        {
            // A field left out of a GraphQL filter arrives as a null member, which the filter converter skips: it
            // filters on nothing. (REST refuses null filter shapes before this point.)
            if (value is null)
                continue;

            if (prefix.Length == 0 && key is And or Or)
            {
                foreach (var item in value as IEnumerable<object?> ?? [])
                {
                    if (item is IReadOnlyDictionary<string, object?> nested)
                        CollectFilter(nested, fields, prefix, paths);
                }
                continue;
            }

            var path = Join(prefix, key);
            var field = fields is null ? null : Find(fields, key);
            // A DTO's filter holds its fields; a scalar's holds operators.
            if (field is not null && !SchemaTypeHelper.IsScalar(field.Type) && value is IReadOnlyDictionary<string, object?> dtoFilter)
                CollectFilter(dtoFilter, field.Fields, path, paths);
            else
                Add(paths, path);
        }
    }

    private static void Add(List<string> paths, string path)
    {
        if (!paths.Contains(path, StringComparer.Ordinal))
            paths.Add(path);
    }

    private static FieldDefinitionResponse? Find(IEnumerable<FieldDefinitionResponse> fields, string name) =>
        fields.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));

    private static string Join(string prefix, string name) => prefix.Length == 0 ? name : $"{prefix}.{name}";

    /// <summary>
    /// Refuses (FORBIDDEN) a legacy raw-JSON <paramref name="filter"/> or <paramref name="sort"/> from a caller that is
    /// not the root tenant when the entity has any field a column rule or the masker could hide from them. The raw JSON
    /// is not parsed into field paths, so the whole argument is refused rather than the fields it names. Allowed:
    /// an argument that is not supplied (null, blank, or <c>{}</c> once trimmed), a filter that is exactly
    /// <c>{"ItemId":"&lt;id&gt;"}</c> or <c>{"_id":"&lt;id&gt;"}</c> in strict JSON (what the client SDK sends to get,
    /// update and delete by id), and any argument on an entity that protects nothing. The refusal names the first
    /// refused argument, the filter before the sort, and never its value.
    /// </summary>
    public static void CheckLegacyArguments(
        IDataAccessPolicyResolutionService resolver,
        AccessPrincipal principal,
        EntityModel entity,
        (string Name, string? Json) filter,
        (string Name, string? Json)? sort = null)
    {
        // The masker leaves the root tenant's rows untouched.
        if (principal.IsRootTenant)
            return;

        string? argument = null;
        if (IsSupplied(filter.Json) && !IsByIdFilter(filter.Json!))
            argument = filter.Name;
        else if (sort is { } sortArgument && IsSupplied(sortArgument.Json))
            argument = sortArgument.Name;
        if (argument is null || !HidesAnyField(resolver, principal, entity.Schema))
            return;

        var message = $"Argument '{argument}' cannot be used on this entity: a column access rule protects some of its fields. Use 'where' and 'order' instead.";
        GatewayOperationActivity.MarkFailed(
            Activity.Current, GatewayFailureKind.Authorization, message, GraphQlConstant.ForbiddenErrorCode);
        throw new GatewayException(GraphQlConstant.ForbiddenErrorCode, message);
    }

    /// <summary>Whether a legacy argument counts as sent: not null, blank, or <c>{}</c> once trimmed.</summary>
    private static bool IsSupplied(string? json) =>
        !string.IsNullOrWhiteSpace(json) && json.Trim() != "{}";

    /// <summary>
    /// A filter that only selects one record by id: strict JSON (no comments, trailing commas or relaxed names), an
    /// object with exactly one member, named <c>ItemId</c> or <c>_id</c>, whose value is a string.
    /// </summary>
    private static bool IsByIdFilter(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return false;

            // Duplicate names are separate members, so {"ItemId":"a","ItemId":"b"} has two.
            using var members = document.RootElement.EnumerateObject();
            if (!members.MoveNext())
                return false;
            var member = members.Current;
            return !members.MoveNext()
                   && member.Name is ItemIdField or IdField
                   && member.Value.ValueKind == JsonValueKind.String;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether a column rule or the masker could hide any field of <paramref name="schema"/> from
    /// <paramref name="principal"/>: a field has its own Custom read level, a read column policy names a field that
    /// is not a row-rule copy (see the class remarks), or the masker hides some path (<see cref="MaskedPaths"/>).
    /// </summary>
    private static bool HidesAnyField(
        IDataAccessPolicyResolutionService resolver, AccessPrincipal principal, SchemaDefinitionExtended schema)
    {
        if (HasOwnCustomReadLevel(schema.Fields))
            return true;

        var paths = QueryClsRowMaskingHelper.GetPathsWithEffectiveReadAccessLevel(schema).Select(t => t.Path).ToList();
        var request = new SchemaAccessRequest(principal, schema, PolicyOperation.READ);
        var policies = resolver.BuildReadProjection(request, paths).ClsReadPolicies;
        if (policies.Any(policy => policy.FieldNames.Any(name =>
                !string.IsNullOrEmpty(name) && !IsRowRuleCopyTarget(schema, name))))
            return true;

        var masked = MaskedPaths(principal, schema, policies);
        return masked.All || masked.Paths.Count > 0;
    }

    /// <summary>A field at any depth (through <c>field.Fields</c>) whose own read level is Custom; an inherited Custom level does not count.</summary>
    private static bool HasOwnCustomReadLevel(IList<FieldDefinitionResponse>? fields) =>
        fields is not null && fields.Any(field =>
            field.ReadAccessLevel == SchemaAccessLevel.Custom || HasOwnCustomReadLevel(field.Fields));
}
