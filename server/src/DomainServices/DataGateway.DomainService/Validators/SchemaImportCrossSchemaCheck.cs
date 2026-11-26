using Blocks.Genesis.DataAccess.Rules;
using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Mappers;
using DataGateway.DomainService.Models.Export;
using DataGateway.DomainService.Repositories;
using DataGateway.DomainService.Schemas;
using MongoDB.Driver;

namespace DataGateway.DomainService.Validators;

/// <summary>
/// The checks of cross-schema access rules (EXISTS_IN / NOT_EXISTS_IN) that need the target definitions, as the
/// policy API runs them: each rule against its target. Targets are the file's schemas, then the
/// project's (a tenant Entity before a system entity of the same name). Imported schemas are tenant schemas. A
/// file without such rules reads nothing. Their shape is checked by <see cref="SchemaImportValidator"/>; a policy
/// whose shape is wrong is reported there only.
/// </summary>
public static class SchemaImportCrossSchemaCheck
{
    /// <summary>The problems grouped by document (element <c>i</c> for <c>documents[i]</c>), prefixed <c>Document[i]</c>.</summary>
    public static async Task<List<List<string>>> ValidateAsync(IDbRepository dbRepository, List<SchemaExportDocument> documents, string tenantId)
    {
        var result = documents.Select(_ => new List<string>()).ToList();
        var checks = new List<(int Document, string Prefix, DataAccessPolicy Policy)>();
        for (var i = 0; i < documents.Count; i++)
        {
            var doc = documents[i];
            foreach (var rls in doc.RowLevelPolicies ?? [])
                checks.Add((i, $"Document[{i}].RowLevelPolicy[{rls.PolicyName}]", rls.MapToRlsPolicy(string.Empty, doc.SchemaName)));
            foreach (var field in doc.Fields ?? [])
                foreach (var cls in field.AccessPolicies ?? [])
                    checks.Add((i, $"Document[{i}].{field.Name}.Policy[{cls.PolicyName}]", cls.MapToClsPolicy(string.Empty, doc.SchemaName, [field.Name])));
        }
        checks.RemoveAll(c => !CrossSchemaPolicyChecks.UsesLookups(c.Policy.RuleGroup) || PolicyLookupRuleCheck.Shape(c.Policy).Count > 0);
        if (checks.Count == 0)
            return result;

        var definitions = documents.Select((doc, i) =>
        {
            var schema = doc.MapToSchemaDefinition();
            schema.ItemId = $"import-document-{i}";
            if (schema.SchemaType == SchemaType.Entity)
                schema.AddDefaultFields();
            return schema;
        }).ToList();

        var inFile = documents.Where(d => d.SchemaType == SchemaType.Entity).Select(d => d.SchemaName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = EntityViewBuilder.PolicyLookupTargetNames(checks.Select(c => c.Policy)).Where(n => !inFile.Contains(n)).ToList();
        if (missing.Count > 0)
        {
            var stored = await dbRepository.GetItemsAsync<SchemaDefinition, SchemaDefinition>(
                Builders<SchemaDefinition>.Filter.And(
                    Builders<SchemaDefinition>.Filter.In(s => s.SchemaName, missing),
                    Builders<SchemaDefinition>.Filter.Eq(s => s.IsDeleted, false)), databaseName: tenantId);
            foreach (var group in (stored ?? []).GroupBy(s => s.SchemaName, StringComparer.Ordinal))
            {
                var tenant = group.FirstOrDefault(s => !s.IsSystemEntity);
                if (tenant is not null)
                    definitions.Add(tenant);
                if ((tenant is null || tenant.SchemaType != SchemaType.Entity)
                    && SystemLookupTargets.Restrict(group.FirstOrDefault(s => s.IsSystemEntity)) is { } system)
                    definitions.Add(system);
            }
        }

        var assembled = CrossSchemaPolicyChecks.Assemble(definitions);
        foreach (var c in checks)
            result[c.Document].AddRange(CrossSchemaPolicyChecks.Problems(c.Policy, assembled[c.Document], assembled).Select(problem => $"{c.Prefix}: {problem}"));
        return result;
    }
}
