using Blocks.Genesis;
using Blocks.Genesis.DataAccess;
using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.Entities.Data;
using MongoDB.Bson;

namespace DataGateway.DomainService.Helpers;

/// <summary>
/// Column (CLS) rules for Create and Edit, checked against a record. The generic input check
/// (<see cref="ClsInputHelper.EvaluateClsPoliciesForInput"/>) has no record, so a rule on a record field such as
/// <c>CreatedBy == {{Auth.UserId}}</c> always let the write through; on reads the same rule is checked per row.
/// Fields whose access for the operation is Custom are checked here: a field a column policy covers is allowed when
/// one of those policies holds, and a field whose own level is Custom with no covering policy is refused (the console
/// shows that as "Nobody"). A field that is Custom only because it inherits the schema's level and that no policy
/// covers keeps today's handling (allowed), so schemas that use only row rules keep working.
/// </summary>
public static class ClsWriteGuard
{
    /// <summary>
    /// The paths among <paramref name="paths"/> the column rules refuse for <paramref name="record"/>: a covered field
    /// is allowed when any covering policy holds for the caller and the record; an uncovered field is refused when its
    /// own level for the operation is Custom. An impersonated (root) caller is never refused.
    /// </summary>
    public static List<string> RefusedPaths(
        AccessPrincipal principal,
        SchemaDefinitionExtended schema,
        PolicyOperation operation,
        IEnumerable<string> paths,
        IDictionary<string, object?> record)
    {
        if (principal.IsRootTenant)
            return [];

        var policies = schema.Policies
            .Where(p => p.PolicyType == PolicyType.CLS && (p.Operation == operation || p.Operation == PolicyOperation.ALL))
            .ToList();
        // Fast path: with no column policy for the operation and no field whose own level is Custom, nothing can be
        // refused, so the sent paths are not looked up one by one.
        if (policies.Count == 0 && !HasOwnCustomField(schema.Fields, operation, depth: 1))
            return [];

        var row = (IDictionary<string, object>)record!;
        var schemaLevel = ClsInputHelper.GetSchemaAccessLevelForOperation(schema, operation);
        var refused = new List<string>();
        foreach (var path in paths.Distinct())
        {
            var field = ClsInputHelper.GetFieldDefForPath(schema, path);
            if (field is null)
                continue;

            var ownLevel = OwnLevel(field, operation);
            var level = ownLevel == SchemaAccessLevel.Inherited ? schemaLevel : ownLevel;
            if (level != SchemaAccessLevel.Custom)
                continue;

            var covering = policies.Where(p => p.CoversPath(path)).ToList();
            var isRefused = covering.Count == 0
                ? ownLevel == SchemaAccessLevel.Custom
                : !covering.Any(p => QueryPolicyRuleEvaluator.RowSatisfiesPolicy(principal, p, row));
            if (isRefused)
                refused.Add(path);
        }
        return refused;
    }

    private static SchemaAccessLevel OwnLevel(FieldDefinitionResponse field, PolicyOperation operation) =>
        operation == PolicyOperation.WRITE ? field.WriteAccessLevel : field.EditAccessLevel;

    /// <summary>
    /// Whether any field, nested ones included, has its own level for the operation at Custom. Only as deep as
    /// <see cref="ClsInputHelper.GetFieldDefForPath"/> resolves paths, so the fast path never skips a field the full
    /// check would find.
    /// </summary>
    private static bool HasOwnCustomField(List<FieldDefinitionResponse>? fields, PolicyOperation operation, int depth)
    {
        if (fields is null || depth > PolicyConstants.MaxNestedLevelIterationLimit)
            return false;
        foreach (var field in fields)
        {
            if (OwnLevel(field, operation) == SchemaAccessLevel.Custom || HasOwnCustomField(field.Fields, operation, depth + 1))
                return true;
        }
        return false;
    }

    /// <summary>
    /// The paths of <paramref name="input"/> whose value differs from <paramref name="stored"/>. A value sent back
    /// unchanged (an edit form posting the whole record) is not a change, so a protected field may be resent freely.
    /// </summary>
    public static List<string> ChangedPaths(IDictionary<string, object?> input, BsonDocument stored)
    {
        var sent = new BsonDocument(input.Select(kv => new BsonElement(kv.Key, BsonValue.Create(kv.Value))));
        return ClsInputHelper.GetAllPathsFromInput(input, prefix: string.Empty)
            .Where(path => !Same(At(sent, path), At(stored, path)))
            .ToList();
    }

    private static BsonValue? At(BsonValue root, string path)
    {
        BsonValue? current = root;
        foreach (var segment in path.Split('.'))
        {
            current = current switch
            {
                BsonDocument document => document.TryGetValue(segment, out var value) ? value : null,
                BsonArray array when int.TryParse(segment, out var index) && index >= 0 && index < array.Count => array[index],
                _ => null,
            };
            if (current is null)
                return null;
        }
        return current;
    }

    /// <summary>Equal values, whatever the order of a document's properties or the width of a number.</summary>
    private static bool Same(BsonValue? sent, BsonValue? stored)
    {
        var sentEmpty = sent is null || sent.IsBsonNull;
        var storedEmpty = stored is null || stored.IsBsonNull;
        if (sentEmpty || storedEmpty)
            return sentEmpty && storedEmpty;

        return (sent, stored) switch
        {
            (BsonDocument a, BsonDocument b) => a.ElementCount == b.ElementCount
                && a.All(element => b.TryGetValue(element.Name, out var other) && Same(element.Value, other)),
            (BsonArray a, BsonArray b) => a.Count == b.Count && a.Zip(b).All(pair => Same(pair.First, pair.Second)),
            // BSON compares numbers by value across int, long and double.
            _ when sent!.IsNumeric && stored!.IsNumeric => sent.CompareTo(stored) == 0,
            _ => sent.Equals(stored),
        };
    }
}
