using System.Diagnostics;
using Blocks.Genesis;
using Blocks.Genesis.DataAccess;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Conversion;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Models.Constants;
using MongoDB.Bson;

namespace DataGateway.DomainService.Helpers;

/// <summary>How a <c>where</c> / <c>order</c> path is treated for the caller (spec #311 §6.1).</summary>
public enum ColumnRuleStatus
{
    /// <summary>No column rule covers the path (or it is <c>ItemId</c>): the condition is used as written.</summary>
    Untouched,

    /// <summary>
    /// The caller may read the field on every row the operation can reach (309-D3): the condition is used as written,
    /// and an <c>order</c> on it is allowed.
    /// </summary>
    Fast,

    /// <summary>The column rules hide the field on every row: each condition is judged on null.</summary>
    Hidden,

    /// <summary>
    /// The column rules hide the field on some rows only: each condition is judged on the real value where the
    /// visibility filter <see cref="ColumnRulePlan.VisibilityOf"/> holds and on null where it does not.
    /// </summary>
    Conditional,

    /// <summary>The path is refused with today's FORBIDDEN code and message.</summary>
    Refused,
}

/// <summary>
/// What <see cref="ColumnRuleGuard.Plan"/> decided for one request's <c>where</c> and <c>order</c> paths: a status per
/// path, the leaf rewrite the where converter applies (<see cref="LeafRewrite"/>), and the refusal, if any, to throw at
/// the guard's step (<see cref="ThrowIfRefused"/>). Built per call; never shared between requests.
/// </summary>
public sealed class ColumnRulePlan
{
    /// <summary>Always false: matches no document (a Hidden condition that does not match null). A new document each time.</summary>
    internal static BsonDocument MatchesNothing() => new("_id", new BsonDocument("$exists", false));

    /// <summary>Always true: matches every document (a Hidden condition that matches null). A new document each time.</summary>
    internal static BsonDocument MatchesEverything() => new("_id", new BsonDocument("$exists", true));

    /// <summary>The prefix of the computed sort keys (<c>__sk0</c>, <c>__sk1</c>, ...) of an aggregation read.</summary>
    internal const string SortKeyPrefix = "__sk";

    private readonly List<string> _paths = [];
    private readonly Dictionary<string, (ColumnRuleStatus Status, BsonDocument? Visibility)> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BsonValue> _sortKeys = new(StringComparer.Ordinal);

    /// <summary>A plan that rewrites and refuses nothing: the root tenant, or a request with no where and no order.</summary>
    public static ColumnRulePlan Empty => new();

    internal ColumnRulePlan()
    {
    }

    /// <summary>
    /// The hook <see cref="Conversion.WhereToMongoFilterConverter"/> calls for each converted scalar condition, or null
    /// when the plan rewrites nothing (every path is Untouched or Fast). Untouched and Fast conditions come back as the
    /// same document, so the filter is byte-identical to a conversion without the hook (spec §5 P2).
    /// </summary>
    public Func<string, BsonDocument, BsonDocument>? LeafRewrite =>
        _entries.Values.Any(e => e.Status is ColumnRuleStatus.Hidden or ColumnRuleStatus.Conditional or ColumnRuleStatus.Refused)
            ? Rewrite
            : null;

    /// <summary>The status of a path (as <see cref="ColumnRuleGuard.PathsOf"/> spells it); Untouched when the plan does not know it.</summary>
    public ColumnRuleStatus StatusOf(string path) =>
        _entries.TryGetValue(path, out var entry) ? entry.Status : ColumnRuleStatus.Untouched;

    /// <summary>The visibility filter V of a Conditional path; null for every other status.</summary>
    public BsonDocument? VisibilityOf(string path) =>
        _entries.TryGetValue(path, out var entry) ? entry.Visibility : null;

    /// <summary>
    /// The computed sort key of an <c>order</c> path that is Hidden or Conditional (spec #312 §6.1): the field's value
    /// where V holds and null elsewhere, or always null. Null for every other path, which sorts on the stored field.
    /// </summary>
    public BsonValue? SortKeyOf(string path) => _sortKeys.GetValueOrDefault(path);

    /// <summary>
    /// The aggregation a list read runs instead of the find when an <c>order</c> path has a computed sort key (spec
    /// #312 §6.2), or null when the read stays a find. <paramref name="sort"/> is the converted <c>order</c>, in
    /// sequence; each of its keys with a computed sort key sorts on <c>__sk&lt;i&gt;</c> instead, and <c>_id</c>
    /// ascending breaks ties unless it is already a key. <paramref name="filter"/> is the first stage, unchanged, and
    /// the projection drops the computed keys, so they never reach the masker or the response.
    /// </summary>
    public IReadOnlyList<BsonDocument>? SortPipeline(BsonDocument filter, BsonDocument? sort, BsonDocument? projection, int skip, int limit)
    {
        if (_sortKeys.Count == 0 || sort is null)
            return null;

        var keys = new BsonDocument();
        var stages = new BsonDocument();
        foreach (var (element, index) in sort.Select((element, index) => (element, index)))
        {
            if (SortKeyOf(element.Name) is { } key)
            {
                var name = SortKeyPrefix + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
                keys.Add(name, key.DeepClone());
                stages.Add(name, element.Value);
            }
            else
            {
                stages.Add(element.Name, element.Value);
            }
        }
        if (keys.ElementCount == 0)
            return null;
        if (!stages.Contains(GraphQlConstant.DbEntityIdFieldName))
            stages.Add(GraphQlConstant.DbEntityIdFieldName, 1);

        return
        [
            new BsonDocument("$match", filter),
            new BsonDocument("$addFields", keys),
            new BsonDocument("$sort", stages),
            new BsonDocument("$skip", skip),
            new BsonDocument("$limit", limit),
            new BsonDocument("$project", WithoutSortKeys(projection, keys)),
        ];
    }

    /// <summary>
    /// The read projection with the computed keys left out: an inclusion projection already leaves them out; an
    /// exclusion-only or empty one gets <c>__sk&lt;i&gt;: 0</c> for each.
    /// </summary>
    private static BsonDocument WithoutSortKeys(BsonDocument? projection, BsonDocument keys)
    {
        var result = projection?.DeepClone().AsBsonDocument ?? new BsonDocument();
        var inclusion = result.Any(e => !(e.Value.IsNumeric && e.Value.ToDouble() == 0) && !(e.Value is BsonBoolean { Value: false }));
        if (!inclusion)
        {
            foreach (var key in keys)
                result[key.Name] = 0;
        }
        return result;
    }

    /// <summary>The first refused path, in the order the paths were first seen, or null when nothing is refused.</summary>
    public string? RefusedPath => _paths.FirstOrDefault(p => _entries[p].Status == ColumnRuleStatus.Refused);

    /// <summary>
    /// Throws today's refusal (FORBIDDEN, "Field '&lt;path&gt;' cannot be used in 'where' or 'order': a column access
    /// rule protects it.") for the first refused path. Includes refusals the leaf rewrite recorded, so call it after
    /// the conversion.
    /// </summary>
    public void ThrowIfRefused()
    {
        var path = RefusedPath;
        if (path is null)
            return;

        var message = $"Field '{path}' cannot be used in 'where' or 'order': a column access rule protects it.";
        GatewayOperationActivity.MarkFailed(
            Activity.Current, GatewayFailureKind.Authorization, message, GraphQlConstant.ForbiddenErrorCode);
        throw new GatewayException(GraphQlConstant.ForbiddenErrorCode, message);
    }

    internal void SetSortKey(string path, BsonValue key) => _sortKeys[path] = key;

    internal void Set(string path, ColumnRuleStatus status, BsonDocument? visibility = null)
    {
        if (!_entries.ContainsKey(path))
            _paths.Add(path);
        _entries[path] = (status, status == ColumnRuleStatus.Conditional ? visibility : null);
    }

    /// <summary>
    /// The leaf rewrite of spec §6.3. A Hidden condition becomes a constant (true when it matches null, else false), so
    /// a typed <c>where</c> never converts to an empty filter; a Conditional one is judged on the real value where V
    /// holds and on null where it does not. A condition that cannot be tested on null refuses its path; it is replaced
    /// by the false constant meanwhile, and so is a condition on a path already refused.
    /// </summary>
    private BsonDocument Rewrite(string path, BsonDocument condition)
    {
        if (!_entries.TryGetValue(path, out var entry))
        {
            // The plan walks the where by exact names and the converter matches field names ignoring case, so a
            // leaf the plan did not see (a differently cased DTO, for example) is not judged here: fail closed.
            Set(path, ColumnRuleStatus.Refused);
            return MatchesNothing();
        }

        switch (entry.Status)
        {
            case ColumnRuleStatus.Untouched:
            case ColumnRuleStatus.Fast:
                return condition;
            case ColumnRuleStatus.Refused:
                return MatchesNothing();
        }

        bool matchesNull;
        try
        {
            matchesNull = BsonFilterMatcher.Matches(NullAt(path), condition);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            // An operator the in-memory matcher cannot check (a geospatial one, for example): fail closed.
            Set(path, ColumnRuleStatus.Refused);
            return MatchesNothing();
        }

        if (entry.Status == ColumnRuleStatus.Hidden)
            return matchesNull ? MatchesEverything() : MatchesNothing();

        // V is shared by every leaf on the path; each clause gets its own copy.
        var visibility = entry.Visibility!;
        var whereVisible = new BsonDocument("$and", new BsonArray { visibility.DeepClone(), condition });
        return matchesNull
            ? new BsonDocument("$or", new BsonArray { whereVisible, new BsonDocument("$nor", new BsonArray { visibility.DeepClone() }) })
            : whereVisible;
    }

    /// <summary>
    /// A document with only <paramref name="path"/> set to null (nested for a DTO path, <c>ItemId</c> stored as
    /// <c>_id</c>): how the field looks on a row where the column rules hide it.
    /// </summary>
    private static BsonDocument NullAt(string path)
    {
        var segments = path.Split('.');
        if (segments[^1] == "ItemId")
            segments[^1] = GraphQlConstant.DbEntityIdFieldName;

        BsonValue value = BsonNull.Value;
        for (var i = segments.Length - 1; i > 0; i--)
            value = new BsonDocument(segments[i], value);
        return new BsonDocument(segments[0], value);
    }
}

/// <summary>
/// Works out the visibility filter V(P) and the fast path of spec #311 §6.2 for one caller, entity and operation.
/// Mirrors the row masker (<see cref="QueryClsRowMaskingHelper.MaskRowByClsPolicies"/>) per prefix, so the filter
/// never treats a value as readable on a row where the masker hides it (rule 2).
/// </summary>
internal sealed class ColumnVisibility(
    AccessPrincipal principal,
    SchemaDefinitionExtended schema,
    IReadOnlyCollection<DataAccessPolicy> clsReadPolicies,
    PolicyOperation operation)
{
    private readonly Dictionary<DataAccessPolicy, Term> _terms = new(ReferenceEqualityComparer.Instance);
    private HashSet<string>? _admittingRowGroups;
    private bool _rowGroupsWorkedOut;

    /// <summary>The status of a path that a column rule protects, with V when it is Conditional.</summary>
    public (ColumnRuleStatus Status, BsonDocument? Visibility) Of(string path)
    {
        try
        {
            return Evaluate(path);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            // Fail closed (A9): a rule that cannot be evaluated, such as an unresolved lookup in a deny policy,
            // refuses the path with today's response, whatever the error.
            return (ColumnRuleStatus.Refused, null);
        }
    }

    private (ColumnRuleStatus, BsonDocument?) Evaluate(string path)
    {
        var deny = Term.Or(clsReadPolicies
            .Where(p => !p.IsAllowPolicy && NamesAtAboveOrBeneath(p, path))
            .Select(TermOf));

        var (allowed, allowHoldsOrRowRulesMatch) = AllowedOf(path);
        var fast = deny.IsFalse && allowHoldsOrRowRulesMatch;

        if (fast)
            return (ColumnRuleStatus.Fast, null);

        var visibility = Term.And(allowed, Term.Not(deny));
        if (visibility.IsFalse)
            return (ColumnRuleStatus.Hidden, null);
        // V folds to true only when an allow holds outright for every prefix and no deny can hold: the fast path.
        return visibility.IsTrue
            ? (ColumnRuleStatus.Fast, null)
            : (ColumnRuleStatus.Conditional, visibility.Filter);
    }

    /// <summary>The allow part of V for <paramref name="path"/>, and whether every prefix is on the fast path.</summary>
    private (Term Allowed, bool Fast) AllowedOf(string path)
    {
        var fast = true;
        var allowed = Term.True;
        foreach (var prefix in DirectlyProtectedPrefixes(path))
        {
            var allowPolicies = clsReadPolicies.Where(p => p.IsAllowPolicy && NamesAtOrBeneath(p, prefix)).ToList();
            var terms = allowPolicies.Select(TermOf).ToList();
            allowed = Term.And(allowed, Term.Or(terms));
            fast &= terms.Any(t => t.IsTrue) || RowRulesMatch(allowPolicies);
        }
        return (allowed, fast);
    }

    /// <summary>
    /// Spec #312 (309-D4, C1): whether a sort key built from V can hold the stored value on a row where the masker
    /// hides it. The masker never counts a comparison with a missing or null value as holding, while MongoDB's
    /// <c>$ne</c>, <c>$nin</c>, <c>$not</c>, <c>{ f: null }</c> and the like match such rows; an allow filter with any of
    /// those can say "readable" where the response shows null. Deny policies only narrow V (the masker ignores them),
    /// so only the allow part counts. Fails closed: true when the rules cannot be evaluated.
    /// </summary>
    public bool MayShowMoreThanTheMasker(string path)
    {
        try
        {
            var (allowed, _) = AllowedOf(path);
            return allowed.Filter is { } filter && VisibilityExpressionTranslator.CanMatchAMissingOrNullOperand(filter);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            return true;
        }
    }

    /// <summary>
    /// The prefixes of <paramref name="path"/> (itself included), shortest first, that the masker treats as directly
    /// protected: a read column policy names the prefix or an ancestor of it (<c>IsPathDirectlyProtectedByCls</c>).
    /// </summary>
    private IEnumerable<string> DirectlyProtectedPrefixes(string path)
    {
        var names = clsReadPolicies.SelectMany(p => p.FieldNames).Where(n => !string.IsNullOrEmpty(n)).ToHashSet(StringComparer.Ordinal);
        var segments = path.Split('.');
        for (var i = 1; i <= segments.Length; i++)
        {
            var prefix = string.Join('.', segments, 0, i);
            if (names.Any(name => name == prefix
                                  || prefix.StartsWith(name + ".", StringComparison.Ordinal)
                                  || DataAccessPolicyHelper.RowPathMatchesSchemaPath(name, prefix)))
                yield return prefix;
        }
    }

    /// <summary>The policies the masker counts for a protected prefix: they name it or a path beneath it.</summary>
    private static bool NamesAtOrBeneath(DataAccessPolicy policy, string prefix) =>
        policy.FieldNames.Any(name => !string.IsNullOrEmpty(name)
                                      && (name == prefix
                                          || name.StartsWith(prefix + ".", StringComparison.Ordinal)
                                          || DataAccessPolicyHelper.RowPathMatchesSchemaPath(name, prefix)));

    /// <summary>A deny policy hides the path when it names the path, an ancestor or a descendant of it.</summary>
    private static bool NamesAtAboveOrBeneath(DataAccessPolicy policy, string path) =>
        policy.FieldNames.Any(name => !string.IsNullOrEmpty(name)
                                      && (name == path
                                          || path.StartsWith(name + ".", StringComparison.Ordinal)
                                          || name.StartsWith(path + ".", StringComparison.Ordinal)));

    /// <summary>
    /// The fast path's second form (309-D3 A'): the entity's level for the operation is Custom, at least one row
    /// policy for the operation admits the caller, and every admitting one has the rule group of one of
    /// <paramref name="allowPolicies"/> (A3). Then the field is readable on every row the operation can reach.
    /// </summary>
    private bool RowRulesMatch(List<DataAccessPolicy> allowPolicies)
    {
        var rowGroups = AdmittingRowGroups();
        if (rowGroups is null)
            return false;
        var columnGroups = allowPolicies.Select(p => RuleGroupIdentity.Of(p.RuleGroup)).ToHashSet(StringComparer.Ordinal);
        return rowGroups.All(columnGroups.Contains);
    }

    /// <summary>The identities of the row policies that admit the caller, or null when the A' form cannot apply.</summary>
    private HashSet<string>? AdmittingRowGroups()
    {
        if (_rowGroupsWorkedOut)
            return _admittingRowGroups;

        var level = operation == PolicyOperation.READ
            ? schema.ReadAccessLevel
            : ClsInputHelper.GetSchemaAccessLevelForOperation(schema, operation);
        if (level != SchemaAccessLevel.Custom)
        {
            _rowGroupsWorkedOut = true;
            return null;
        }

        // The row rules the operation's gate applies: READ also counts ALL; a mutation only its own operation.
        var admitting = schema.Policies
            .Where(p => p.PolicyType == PolicyType.RLS && p.IsAllowPolicy
                        && (p.Operation == operation || (operation == PolicyOperation.READ && p.Operation == PolicyOperation.ALL)))
            .Where(p => !TermOf(p).IsFalse)
            .Select(p => RuleGroupIdentity.Of(p.RuleGroup))
            .ToHashSet(StringComparer.Ordinal);
        // Set only once worked out: an evaluation that throws refuses this path and is tried again for the next one.
        _admittingRowGroups = admitting.Count > 0 ? admitting : null;
        _rowGroupsWorkedOut = true;
        return _admittingRowGroups;
    }

    /// <summary>E(policy): not granted is false, granted with no data filter is true, otherwise the filter.</summary>
    private Term TermOf(DataAccessPolicy policy)
    {
        if (_terms.TryGetValue(policy, out var term))
            return term;
        var result = policy.EvaluatePolicy(principal);
        if (!result.IsAccessGranted)
            term = Term.False;
        else if (!result.RequiresDataFilter || result.DataFilter.ElementCount == 0)
            term = Term.True;
        else
            term = Term.Of(result.DataFilter);
        _terms[policy] = term;
        return term;
    }
}

/// <summary>
/// A filter with its constants folded: always true, always false, or a one-element Mongo filter document (the where
/// converter flattens a DTO's <c>$and</c> by reading each clause's first element, so every clause has exactly one).
/// </summary>
internal readonly record struct Term(bool? Constant, BsonDocument? Filter)
{
    public static Term True { get; } = new(true, null);
    public static Term False { get; } = new(false, null);

    public bool IsTrue => Constant == true;
    public bool IsFalse => Constant == false;

    public static Term Of(BsonDocument filter) =>
        new(null, filter.ElementCount == 1
            ? filter
            : new BsonDocument("$and", new BsonArray(filter.Select(e => new BsonDocument(e.Name, e.Value)))));

    /// <summary>OR: true when any term is true; false terms drop out; nothing left is false.</summary>
    public static Term Or(IEnumerable<Term> terms)
    {
        var filters = new List<BsonDocument>();
        foreach (var term in terms)
        {
            if (term.IsTrue)
                return True;
            if (term.Filter is { } filter)
                filters.Add(filter);
        }
        return filters.Count switch
        {
            0 => False,
            1 => new Term(null, filters[0]),
            _ => new Term(null, new BsonDocument("$or", new BsonArray(filters))),
        };
    }

    /// <summary>AND of two terms: false when either is false; a true term, or one equal to the other, drops out.</summary>
    public static Term And(Term left, Term right)
    {
        if (left.IsFalse || right.IsFalse)
            return False;
        if (left.IsTrue)
            return right;
        if (right.IsTrue || left.Filter!.Equals(right.Filter))
            return left;
        return new Term(null, new BsonDocument("$and", new BsonArray { left.Filter, right.Filter! }));
    }

    public static Term Not(Term term)
    {
        if (term.IsTrue)
            return False;
        if (term.IsFalse)
            return True;
        return new Term(null, new BsonDocument("$nor", new BsonArray { term.Filter! }));
    }
}

/// <summary>
/// When two rule groups count as identical (309-D3, A3): the same logical operator, the same rules (sources, operands,
/// operator, static value, right operands, reference) and the same nested groups, with the order of rules and nested
/// groups inside a group free. Compared as an ordinal canonical text, before lookup resolution; descriptions, policy
/// names, priorities and field names do not count.
/// </summary>
internal static class RuleGroupIdentity
{
    public static string Of(PolicyRuleGroup? group)
    {
        if (group is null)
            return "null";
        var parts = group.Rules.Select(Of)
            .Concat(group.NestedGroups.Select(nested => "G" + Of(nested)))
            .Order(StringComparer.Ordinal);
        return $"{group.LogicalOperator}({string.Join(",", parts)})";
    }

    private static string Of(PolicyRule rule)
    {
        var rightOperands = string.Join(",", rule.RightOperands.Select(Quote));
        var reference = rule.Reference is { } r ? $"{Quote(r.SchemaName)}.{Quote(r.FieldName)}:{Of(r.Filter)}" : "null";
        return $"R[{rule.LeftSource}|{Quote(rule.LeftOperand)}|{rule.Operator}|{rule.RightSource}|{Quote(rule.RightOperand)}|[{rightOperands}]|{StaticValue(rule.StaticValue)}|{reference}]";
    }

    private static string StaticValue(object? value)
    {
        if (value is null)
            return "null";
        try
        {
            return value.GetType().FullName + ":" + System.Text.Json.JsonSerializer.Serialize(value);
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or System.Text.Json.JsonException)
        {
            // Not serializable: never identical to anything, so the fast path is not taken on it.
            return "unique:" + Guid.NewGuid().ToString("N");
        }
    }

    private static string Quote(string? text) => System.Text.Json.JsonSerializer.Serialize(text);
}
