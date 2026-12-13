using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Models.Constants;

namespace DataGateway.DomainService.Helpers;

/// <summary>
/// The PII field paths of one entity of a published schema version, for the schema data export (spec #345 §6.5): every
/// field flagged <see cref="FieldDefinition.IsPIIData"/> at the top level or inside DTO types (also arrays of DTOs), as a
/// dot-joined path, distinct and ordinally sorted. DTOs are followed by a field's <c>Type</c> as deep as
/// <see cref="GraphQlConstant.MaxNestedLevelIterationLimit"/> levels (as <see cref="SchemaDefinitionReferenceHelper"/>
/// stores the inner copies), and the entity's own dotted inner copies count too, so a flag on either is honoured.
/// </summary>
public static class SchemaDataPiiPaths
{
    public static IReadOnlyList<string> Collect(SchemaDefinition entity, IReadOnlyDictionary<string, SchemaDefinition> dtos)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(dtos);

        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in entity.Fields ?? [])
        {
            if (IsInnerCopy(field))
            {
                if (field.IsPIIData)
                    paths.Add(field.Name);
                continue;
            }

            Visit(field, field.Name, dtos, paths, depth: 0);
        }

        return [.. paths.Order(StringComparer.Ordinal)];
    }

    /// <summary>A dotted inner copy of a DTO field (<c>customer.email</c>), not a property of its own.</summary>
    internal static bool IsInnerCopy(FieldDefinition field) => field.Name.Contains('.', StringComparison.Ordinal);

    private static void Visit(FieldDefinition field, string path, IReadOnlyDictionary<string, SchemaDefinition> dtos, HashSet<string> paths, int depth)
    {
        if (string.IsNullOrEmpty(field.Name))
            return;
        if (field.IsPIIData)
            paths.Add(path);

        // DTOs may refer to each other: the nesting limit ends a cycle.
        if (depth >= GraphQlConstant.MaxNestedLevelIterationLimit || !dtos.TryGetValue(field.Type ?? string.Empty, out var dto))
            return;

        foreach (var inner in dto.Fields ?? [])
        {
            if (!IsInnerCopy(inner))
                Visit(inner, $"{path}.{inner.Name}", dtos, paths, depth + 1);
        }
    }
}
