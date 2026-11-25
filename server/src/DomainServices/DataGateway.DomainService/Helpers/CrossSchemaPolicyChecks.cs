using Blocks.Genesis.DataAccess.Evaluation;
using Blocks.Genesis.DataAccess.Lookups;
using Blocks.Genesis.DataAccess.Rules;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Schemas;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;

namespace DataGateway.DomainService.Helpers;

/// <summary>
/// The save-time checks of cross-schema access rules (EXISTS_IN / NOT_EXISTS_IN) that need the target definitions:
/// the switch (<see cref="PolicyLookupRuleCheck.Level"/>) and each rule against its target
/// (<see cref="PolicyLookupRuleCheck.Targets"/>), shared by the policy API and schema import. The schemas are
/// assembled the way the gateway builds them (<see cref="SchemaAssembler"/>), so a rule saved here fits at runtime.
/// </summary>
public static class CrossSchemaPolicyChecks
{
    /// <summary>True when the rule group, at any depth, has an EXISTS_IN / NOT_EXISTS_IN rule. Null-safe.</summary>
    public static bool UsesLookups(PolicyRuleGroup? group) =>
        group is not null
        && ((group.Rules ?? []).Any(r => r?.Operator is PolicyOperator.EXISTS_IN or PolicyOperator.NOT_EXISTS_IN)
            || (group.NestedGroups ?? []).Any(UsesLookups));

    /// <summary>
    /// Stored definitions as the gateway assembles them: tenant schemas through <see cref="SchemaAssembler.Assemble"/>
    /// (on copies: it repairs the definitions it is given), system entities through
    /// <see cref="SchemaAssembler.SystemTarget"/>. In the order given; with no policies.
    /// </summary>
    public static List<SchemaDefinitionExtended> Assemble(IReadOnlyList<SchemaDefinition> schemas)
    {
        var tenant = SchemaAssembler.Assemble(new SchemaSource
        {
            SchemaDefinitions = schemas.Where(s => !s.IsSystemEntity).Select(Copy).ToList(),
        });
        var tenantQueue = new Queue<SchemaDefinitionExtended>(tenant);
        return schemas.Select(s => s.IsSystemEntity ? SchemaAssembler.SystemTarget(s) : tenantQueue.Dequeue()).ToList();
    }

    private static SchemaDefinition Copy(SchemaDefinition schema) => BsonSerializer.Deserialize<SchemaDefinition>(schema.ToBsonDocument());

    /// <summary>
    /// Why <paramref name="policy"/> can't be saved on <paramref name="policySchema"/> (whose policies become just this
    /// one) with <paramref name="candidates"/> as the schemas its rules may look into, at <paramref name="level"/>:
    /// every message, the switch first. Empty when it may.
    /// </summary>
    public static IReadOnlyList<string> Problems(DataAccessPolicy policy, SchemaDefinitionExtended policySchema,
        IReadOnlyCollection<SchemaDefinitionExtended> candidates, CrossSchemaAccessLevel level)
    {
        var messages = new List<string>();
        if (PolicyLookupRuleCheck.Level(policy, policySchema.IsSystemEntity, level) is { } refusal)
            messages.Add(refusal);
        policySchema.Policies = [policy];
        messages.AddRange(PolicyLookupRuleCheck.Targets(policy, policySchema, AccessLookupTargets.Build(policySchema, candidates)));
        return messages.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>The switch's current level; Off when there is none.</summary>
    public static CrossSchemaAccessLevel LevelOf(Microsoft.Extensions.Options.IOptionsMonitor<CrossSchemaAccessOptions>? options) =>
        options?.CurrentValue?.CrossSchemaAccessRules ?? CrossSchemaAccessLevel.Off;
}
