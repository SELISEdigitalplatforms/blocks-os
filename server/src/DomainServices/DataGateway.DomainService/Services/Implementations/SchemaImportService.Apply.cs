using Blocks.Genesis.Entities.Data;
using DataGateway.DomainService.Entities;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Models.Export;
using DataGateway.DomainService.Models.Import;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Validators;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using SortDirection = DataGateway.DomainService.Models.SortDirection;

namespace DataGateway.DomainService.Services;

/// <summary>The import job: the reviewed path (event with Items) and the audit record of both paths.</summary>
public partial class SchemaImportService
{
    public const string AuditActionSchemaImport = "schema-import";
    public const string AuditResourceTypeSchemaImport = "SchemaImport";

    /// <summary>The FailedIndexes reason of an index call that threw instead of returning a SchemaIndexService code.</summary>
    public const string IndexCallFailed = "INDEX_CALL_FAILED";

    private enum PartDecision { Done, Write, Stale }

    /// <inheritdoc />
    public async Task<SchemaImportResult> ImportAsync(SchemaImportEvent importEvent, byte[] jsonBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(importEvent.ProjectKey);
        SchemaImportResult result;
        string options;
        if (importEvent.Items is null)
        {
            // Queued before the review existed: every schema of the file, no stale check, as before.
            var file = SchemaExchangeCodec.Read(jsonBytes);
            options = string.Join(", ", file.IsLegacy ? ["Legacy"] : SchemaExchangeCodec.OptionNames(file.Options));
            result = new SchemaImportResult();
            var written = await ProcessImportAsync(importEvent, jsonBytes, result);
            _logger.LogInformation("Schema import (no review) wrote {Count} schemas for fileId={FileId}", written, importEvent.FileId);
        }
        else
        {
            (result, options) = await ImportReviewedAsync(importEvent, jsonBytes);
        }

        if (result.ImportedSchemaCount > 0)
            await InsertImportAuditAsync(importEvent, result, options);
        return result;
    }

    /// <summary>
    /// The reviewed import: the analysis runs again (the event's hashes are the API's, the request is never trusted).
    /// Per selected schema and in-scope part: equal to the file means already done, equal to what the API checked means
    /// write it, anything else skips the whole schema as changed after the review.
    /// </summary>
    private async Task<(SchemaImportResult Result, string Options)> ImportReviewedAsync(SchemaImportEvent importEvent, byte[] jsonBytes)
    {
        var tenantId = importEvent.ProjectKey;
        if (jsonBytes.Length > SchemaImportFileReader.MaxFileBytes)
            throw new SchemaImportValidationException([$"The file is larger than {SchemaImportFileReader.MaxFileBytes / (1024 * 1024)} MB."]);
        var file = SchemaExchangeCodec.Read(jsonBytes);
        if (!string.Equals(file.ContentHash, importEvent.ContentHash, StringComparison.OrdinalIgnoreCase))
            throw new SchemaImportValidationException([SchemaExchangeCodec.ChangedAfterReview]);
        if (SchemaImportAnalyzer.HasNullEntries(file))
            throw new SchemaImportValidationException([SchemaExchangeCodec.NotAnExportFile]);
        SchemaImportAnalyzer.Prepare(file);
        var options = string.Join(", ", file.IsLegacy ? ["Legacy"] : SchemaExchangeCodec.OptionNames(file.Options));

        var analysis = await _analyzer.AnalyzeAsync(file, tenantId, runDuplicateChecks: false);
        var result = new SchemaImportResult();
        var changeLogs = new List<SchemaChangeLog>();
        await using var indexes = new ImportIndexScope(_scopeFactory);

        foreach (var item in importEvent.Items!)
        {
            var row = analysis.Rows.FirstOrDefault(r => r.SchemaName == item.SchemaName);
            if (row is null || row.IsBlocked)
            {
                result.Skipped.Add(new SchemaImportSkipped(item.SchemaName, SchemaImportResult.BlockedReason(row?.ReasonCode ?? SchemaImportReasonCode.Invalid)));
                continue;
            }

            var decisions = Decide(analysis, row, item);
            if (decisions.ContainsValue(PartDecision.Stale))
            {
                _logger.LogInformation("Schema import: {SchemaName} changed after the review; skipped", row.SchemaName);
                result.Skipped.Add(new SchemaImportSkipped(row.SchemaName, SchemaImportResult.ChangedAfterPreview));
                continue;
            }

            var wasNew = row.Stored is null;
            var wrote = await WriteSchemaAsync(analysis, row, item, decisions, indexes, changeLogs, result, tenantId, importEvent.NeverDelete);
            (wrote ? wasNew ? result.Created : result.Updated : result.Unchanged).Add(row.SchemaName);
        }

        await BulkInsertChangeLogsAsync(changeLogs, tenantId);
        _logger.LogInformation("Schema import for fileId={FileId}: created={Created}, updated={Updated}, unchanged={Unchanged}, skipped={Skipped}, failedIndexes={Failed}",
            importEvent.FileId, result.Created.Count, result.Updated.Count, result.Unchanged.Count, result.Skipped.Count, result.FailedIndexes.Count);
        return (result, options);
    }

    private static Dictionary<string, PartDecision> Decide(SchemaImportAnalysis analysis, SchemaImportAnalysisRow row, SchemaImportEventItem item)
    {
        // A schema that was new at the check but exists now (no lock): when its schema part already equals the file,
        // it is this import's own earlier write (a crash before the other parts), so the remaining parts resume as
        // usual (C10, C22). Otherwise someone else created it: only parts already equal to the file are done, any other
        // part makes it stale (D27).
        var createdByOther = item.ExpectedFingerprint is null && row.Stored is not null && row.Current.Schema != row.IncomingParts.Schema;
        PartDecision DecidePart(string? current, string? incoming, string? expected) =>
            current == incoming ? PartDecision.Done
            : createdByOther ? PartDecision.Stale
            : current == expected ? PartDecision.Write
            : PartDecision.Stale;

        var decisions = new Dictionary<string, PartDecision>
        {
            ["schema"] = DecidePart(row.Current.Schema, row.IncomingParts.Schema, item.ExpectedParts.Schema),
        };
        if (analysis.PoliciesInScope)
            decisions["policies"] = DecidePart(row.Current.Policies, row.IncomingParts.Policies, item.ExpectedParts.Policies);
        if (analysis.ValidationsInScope)
            decisions["validations"] = DecidePart(row.Current.Validations, row.IncomingParts.Validations, item.ExpectedParts.Validations);
        if (analysis.IndexesInScope)
            decisions["indexes"] = DecidePart(row.Current.Indexes, row.IncomingParts.Indexes, item.ExpectedParts.Indexes);
        return decisions;
    }

    /// <summary>
    /// Writes one schema in order: IsUniqueData drops, schema, policies, validations, then indexes (file list: drops
    /// before creates; otherwise the IsUniqueData creates), then 2dsphere. Returns whether anything was written.
    /// With <paramref name="neverDelete"/> (environment migration) no policy, validation row or index is deleted.
    /// </summary>
    private async Task<bool> WriteSchemaAsync(SchemaImportAnalysis analysis, SchemaImportAnalysisRow row, SchemaImportEventItem item,
        Dictionary<string, PartDecision> decisions, ImportIndexScope indexes, List<SchemaChangeLog> changeLogs, SchemaImportResult result, string tenantId,
        bool neverDelete)
    {
        var wrote = false;
        var schemaId = row.Incoming.ItemId;
        var uniqueOps = analysis.IndexesInScope ? [] : item.UniqueIndexOps ?? [];

        // The planned operations are replayed, not recomputed from the flag: a run that crashed after the schema write
        // still finishes them. Each is skipped when already done.
        foreach (var op in uniqueOps.Where(o => o.Op == UniqueIndexOp.Drop && !neverDelete))
        {
            var auto = SchemaImportAnalyzer.AutoManagedIndex(row.CurrentIndexes, op.FieldName);
            if (auto is not null)
                wrote |= await RunIndexCallAsync(row, op.IndexName, result, () => indexes.Service.DeleteIndexAsync(auto.ItemId, tenantId, notify: false));
        }

        if (decisions["schema"] == PartDecision.Write)
        {
            await _dbRepository.UpsertAsync(row.Incoming, tenantId);
            BuildChangeLog(schemaId, row.ChangeType, changeLogs);
            wrote = true;
        }

        if (decisions.GetValueOrDefault("policies") == PartDecision.Write)
            wrote |= await WritePoliciesAsync(row, changeLogs, tenantId, neverDelete);

        if (decisions.GetValueOrDefault("validations") == PartDecision.Write)
            wrote |= await WriteValidationsAsync(analysis, row, changeLogs, tenantId, neverDelete);

        if (decisions.GetValueOrDefault("indexes") == PartDecision.Write)
        {
            foreach (var index in neverDelete ? [] : row.IndexesToDrop)
                wrote |= await RunIndexCallAsync(row, index.Name, result, () => indexes.Service.DeleteIndexAsync(index.ItemId, tenantId, notify: false));
            foreach (var index in row.IndexesToCreate)
                wrote |= await RunIndexCallAsync(row, index.Name, result, () => indexes.Service.CreateIndexAsync(new CreateSchemaIndexRequest
                {
                    SchemaDefinitionItemId = schemaId,
                    Name = index.Name,
                    IsUnique = index.IsUnique,
                    Fields = (index.Fields ?? []).Select(f => new IndexFieldRequest { FieldName = f.FieldName, Direction = f.Direction < 0 ? SortDirection.DESC : SortDirection.ASC }).ToList(),
                }, tenantId, notify: false));
        }

        foreach (var op in uniqueOps.Where(o => o.Op == UniqueIndexOp.Create))
        {
            if (SchemaImportAnalyzer.AutoManagedIndex(row.CurrentIndexes, op.FieldName) is not null)
                continue;
            wrote |= await RunIndexCallAsync(row, op.IndexName, result, () => indexes.Service.CreateIndexAsync(new CreateSchemaIndexRequest
            {
                SchemaDefinitionItemId = schemaId,
                Fields = [new IndexFieldRequest { FieldName = op.FieldName, Direction = SortDirection.ASC }],
                IsUnique = true,
            }, tenantId, notify: false));
        }

        if (row.Stored is not null || wrote)
            await EnsureGeoJsonIndexesAsync([new ImportedSchema(row.Document, row.Incoming, row.ChangeType, null)], tenantId);
        return wrote;
    }

    /// <summary>
    /// One index call of the import. Its failure is reported in FailedIndexes and the import goes on;
    /// INDEX_ALREADY_EXISTS (an identical index made meanwhile, or a redelivery) and INDEX_NOT_FOUND count as done.
    /// Returns whether the call changed something.
    /// </summary>
    private async Task<bool> RunIndexCallAsync(SchemaImportAnalysisRow row, string indexName, SchemaImportResult result, Func<Task<ServiceResponse<ActionResponse>>> call)
    {
        string code;
        try
        {
            var response = await call();
            if (response.IsSuccess)
                return true;
            code = ErrorCode(response);
            if (code is "INDEX_ALREADY_EXISTS" or "INDEX_NOT_FOUND")
                return false;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Schema import: index {IndexName} of {SchemaName} failed; the import goes on", indexName, row.SchemaName);
            code = IndexCallFailed;
        }

        result.FailedIndexes.Add(new SchemaImportFailedIndex(row.SchemaName, indexName, code));
        return false;
    }

    /// <summary>The policy diff of the review: removed deleted (kept with <paramref name="neverDelete"/>), added inserted, changed updated in place.</summary>
    private async Task<bool> WritePoliciesAsync(SchemaImportAnalysisRow row, List<SchemaChangeLog> changeLogs, string tenantId, bool neverDelete)
    {
        var diff = row.PolicyDiff;
        var schemaId = row.Incoming.ItemId;
        var removed = neverDelete ? [] : diff.Removed.Select(i => (DataAccessPolicy)i.Value).ToList();
        var added = diff.Added.Select(i => (DataAccessPolicy)i.Value).ToList();
        if (removed.Count > 0)
        {
            await _dbRepository.DeleteManyAsync(Builders<DataAccessPolicy>.Filter.In(p => p.ItemId, removed.Select(p => p.ItemId)), tenantId);
            removed.ForEach(_ => BuildChangeLog(schemaId, SchemaChangeType.SchemaPolicyDelete, changeLogs));
        }

        if (added.Count > 0)
        {
            added.ForEach(p => p.InjectDefaultValue());
            await _dbRepository.InsertManyAsync(added, tenantId);
            added.ForEach(_ => BuildChangeLog(schemaId, SchemaChangeType.SchemaPolicyCreate, changeLogs));
        }

        var changed = diff.Changed.Select(c =>
        {
            var current = (DataAccessPolicy)c.Mine.Value;
            var incoming = (DataAccessPolicy)c.Incoming.Value;
            current.PolicyDescription = incoming.PolicyDescription;
            current.RuleGroup = incoming.RuleGroup;
            current.Priority = incoming.Priority;
            current.IsAllowPolicy = incoming.IsAllowPolicy;
            current.FieldNames = incoming.FieldNames;
            current.SchemaId = incoming.SchemaId;
            return current;
        }).ToList();
        if (changed.Count > 0)
        {
            await _dbRepository.UpdateManyAsync(changed, tenantId);
            changed.ForEach(_ => BuildChangeLog(schemaId, SchemaChangeType.SchemaPolicyUpdate, changeLogs));
        }

        return removed.Count + added.Count + changed.Count > 0;
    }

    /// <summary>
    /// Validation rows of the file's fields get the file's rules (only rows that differ are written); with the option
    /// in a version 2 file, rows with rules on other fields are deleted. A legacy file leaves other rows untouched, and
    /// so does <paramref name="neverDelete"/>, which also keeps a field's extra rows.
    /// </summary>
    private async Task<bool> WriteValidationsAsync(SchemaImportAnalysis analysis, SchemaImportAnalysisRow row, List<SchemaChangeLog> changeLogs, string tenantId,
        bool neverDelete)
    {
        var schemaId = row.Incoming.ItemId;
        var rowsByField = row.CurrentValidations.GroupBy(v => v.FieldName, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var toUpdate = new List<DataValidation>();
        var toInsert = new List<DataValidation>();
        var toDelete = new List<DataValidation>();

        foreach (var (fieldName, rules) in row.IncomingValidations)
        {
            var existing = rowsByField.GetValueOrDefault(fieldName) ?? [];
            if (SchemaImportAnalyzer.SameRules(existing.SelectMany(v => v.Validations ?? []), rules))
                continue;
            if (existing.Count == 0)
            {
                var validation = new DataValidation { SchemaId = schemaId, FieldName = fieldName, Validations = rules };
                validation.InjectDefaultValue();
                toInsert.Add(validation);
                continue;
            }

            existing[0].Validations = rules;
            toUpdate.Add(existing[0]);
            toDelete.AddRange(existing.Skip(1));
        }

        if (!analysis.File.IsLegacy)
            toDelete.AddRange(rowsByField
                .Where(p => !row.IncomingValidations.ContainsKey(p.Key))
                .SelectMany(p => p.Value)
                .Where(v => (v.Validations?.Count ?? 0) > 0));

        if (toUpdate.Count > 0)
            await _dbRepository.UpdateManyAsync(toUpdate, tenantId);
        if (toInsert.Count > 0)
            await _dbRepository.InsertManyAsync(toInsert, tenantId);
        if (neverDelete)
            toDelete.Clear();
        if (toDelete.Count > 0)
            await _dbRepository.DeleteManyAsync(Builders<DataValidation>.Filter.In(v => v.ItemId, toDelete.Select(v => v.ItemId)), tenantId);

        toUpdate.ForEach(_ => BuildChangeLog(schemaId, SchemaChangeType.SchemaFieldValidationUpdate, changeLogs));
        toInsert.ForEach(_ => BuildChangeLog(schemaId, SchemaChangeType.SchemaFieldValidationCreate, changeLogs));
        toDelete.ForEach(_ => BuildChangeLog(schemaId, SchemaChangeType.SchemaFieldValidationDelete, changeLogs));
        return toUpdate.Count + toInsert.Count + toDelete.Count > 0;
    }

    /// <summary>One <c>ObjectAuditLogs</c> row per import that wrote something; a no-op redelivery adds none.</summary>
    private async Task InsertImportAuditAsync(SchemaImportEvent importEvent, SchemaImportResult result, string options)
    {
        var record = AuditLogDocument.Build(
            action: AuditActionSchemaImport,
            resourceType: AuditResourceTypeSchemaImport,
            resourceId: importEvent.FileId,
            userId: importEvent.CallerUserId ?? string.Empty,
            tenantId: importEvent.ProjectKey,
            detail: new Dictionary<string, string>
            {
                ["Created"] = result.Created.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Updated"] = result.Updated.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Skipped"] = result.Skipped.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Options"] = options,
            },
            organizationId: importEvent.CallerOrganizationId);
        try
        {
            await _dbRepository.InsertAsync(AuditLogDocument.CollectionName, record, importEvent.ProjectKey);
        }
        catch (Exception ex)
        {
            // The import itself is done; a missing audit row is logged, not turned into a failed import.
            _logger.LogError(ex, "Schema import: could not write the audit record for fileId={FileId}", importEvent.FileId);
        }
    }
}
