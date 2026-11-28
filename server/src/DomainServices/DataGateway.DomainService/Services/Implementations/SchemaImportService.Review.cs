using Blocks.Genesis;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Models;
using DataGateway.DomainService.Models.Constants;
using DataGateway.DomainService.Models.Events;
using DataGateway.DomainService.Models.Export;
using DataGateway.DomainService.Models.Import;
using DataGateway.DomainService.Models.Responses;
using DataGateway.DomainService.Validators;
using FluentValidation.Results;
using Microsoft.Extensions.Logging;

namespace DataGateway.DomainService.Services;

/// <summary>The import review (preview) and the apply check that queues the job.</summary>
public partial class SchemaImportService
{
    private const string FileIdRequired = "File_Id_Is_Required.";

    /// <inheritdoc />
    public async Task<ServiceResponse<SchemaImportPreview>> PreviewImportAsync(SchemaImportPreviewRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.FileId))
            return FileIdMissing<SchemaImportPreview>();
        var tenantId = CallerTenantId();

        var (file, error) = await ReadFileAsync<SchemaImportPreview>(request.FileId, cancellationToken);
        if (error is not null)
            return error;

        var analysis = await _analyzer.AnalyzeAsync(file!, tenantId, runDuplicateChecks: true, cancellationToken);
        var preview = analysis.ToPreview(out var compareJson);
        _logger.LogInformation("Schema import preview: fileId={FileId}, projectKey={ProjectKey}, rows={Rows}, blocked={Blocked}, compareJsonIncluded={CompareJsonIncluded}, compareJsonOmitted={CompareJsonOmitted}, compareJsonBytes={CompareJsonBytes}",
            request.FileId, tenantId, analysis.Rows.Count, analysis.Rows.Count(r => r.IsBlocked), compareJson.Included, compareJson.Omitted, compareJson.UsedBytes);
        return new ServiceResponse<SchemaImportPreview>().SetSuccess(preview);
    }

    /// <inheritdoc />
    public async Task<ServiceResponse<ActionResponse>> InitiateImportAsync(ImportSchemaRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.FileId))
            return FileIdMissing<ActionResponse>();
        if (request.Items is not { Count: > 0 })
            return Error<ActionResponse>(SchemaImportErrorCode.PreviewRequired, 400);
        var context = BlocksContext.GetContext();
        var tenantId = CallerTenantId();

        var (file, error) = await ReadFileAsync<ActionResponse>(request.FileId, CancellationToken.None);
        if (error is not null)
            return error;
        // An empty hash is the same as none (a legacy file has none).
        var contentHash = string.IsNullOrWhiteSpace(request.ContentHash) ? null : request.ContentHash.Trim();
        if (!string.Equals(contentHash, file!.ContentHash, StringComparison.OrdinalIgnoreCase))
            return Error<ActionResponse>(SchemaImportErrorCode.FileChanged, 409);

        var analysis = await _analyzer.AnalyzeAsync(file, tenantId, runDuplicateChecks: false);
        var check = CheckSelection(analysis, request.Items);
        if (check is not null)
            return check;
        var selected = request.Items.Select(i => analysis.Rows.Single(r => r.SchemaName == i!.SchemaName)).ToList();

        var stale = request.Items.Zip(selected)
            .Where(p => !string.Equals(p.First!.ExpectedFingerprint, p.Second.CurrentFingerprint, StringComparison.OrdinalIgnoreCase))
            .Select(p => new ValidationFailure(p.Second.SchemaName, SchemaImportErrorCode.SchemaChangedAfterPreview))
            .ToList();
        if (stale.Count > 0)
            return Error<ActionResponse>(SchemaImportErrorCode.SchemaChangedAfterPreview, 409, stale);

        var dependencyCheck = await CheckDependenciesAsync(analysis, selected, tenantId);
        if (dependencyCheck is not null)
            return dependencyCheck;

        await _messageClient.SendToConsumerAsync(new ConsumerMessage<SchemaImportEvent>
        {
            ConsumerName = GraphQlConstant.DataGatewayQueueName,
            Payload = new SchemaImportEvent
            {
                FileId = request.FileId,
                ProjectKey = tenantId,
                MessageCoRelationId = request.MessageCoRelationId,
                CallerUserId = context?.UserId ?? string.Empty,
                CallerTenantId = context?.OriginalTenantId ?? string.Empty,
                CallerOrganizationId = context?.OrganizationId ?? string.Empty,
                ContentHash = file.ContentHash,
                // What the job checks against comes from this analysis, never from the request body.
                Items = selected.Select(r => new SchemaImportEventItem
                {
                    SchemaName = r.SchemaName,
                    ExpectedFingerprint = r.CurrentFingerprint,
                    ExpectedParts = new SchemaImportPartHashes
                    {
                        Schema = r.Current.Schema,
                        Policies = r.Current.Policies,
                        Validations = r.Current.Validations,
                        Indexes = r.Current.Indexes,
                    },
                    UniqueIndexOps = r.UniqueIndexOps.ToList(),
                }).ToList(),
            }
        });

        _logger.LogInformation("Schema import initiated: fileId={FileId}, projectKey={ProjectKey}, items={Items}", request.FileId, tenantId, selected.Count);
        return new ServiceResponse<ActionResponse>().SetSuccess(new ActionResponse { Acknowledged = true, ItemId = request.FileId });
    }

    /// <summary>Every item must name one schema of the file, once, and not a blocked one.</summary>
    private static ServiceResponse<ActionResponse>? CheckSelection(SchemaImportAnalysis analysis, List<ImportSchemaItem> items)
    {
        var errors = new List<ValidationFailure>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (item is null)
            {
                errors.Add(new ValidationFailure(string.Empty, SchemaImportErrorCode.SchemaNotInFile));
                continue;
            }

            var name = item.SchemaName ?? string.Empty;
            var rows = analysis.Rows.Where(r => r.SchemaName == name).ToList();
            if (!seen.Add(name))
                errors.Add(new ValidationFailure(name, SchemaImportErrorCode.DuplicateItem));
            else if (rows.Count == 0)
                errors.Add(new ValidationFailure(name, SchemaImportErrorCode.SchemaNotInFile));
            else if (rows.Count > 1 || rows[0].IsBlocked)
                errors.Add(new ValidationFailure(name, SchemaImportErrorCode.BlockedPrefix + (rows[0].ReasonCode ?? SchemaImportReasonCode.DuplicateInFile)));
        }

        return errors.Count == 0 ? null : Error<ActionResponse>(SchemaImportErrorCode.SelectionInvalid, 400, errors);
    }

    /// <summary>
    /// Every schema a selected one requires must be selected too; then the validator and the cross-schema rule check
    /// run on the selected documents alone, so a reference or lookup to an unselected file schema resolves to the project.
    /// </summary>
    private async Task<ServiceResponse<ActionResponse>?> CheckDependenciesAsync(SchemaImportAnalysis analysis, List<SchemaImportAnalysisRow> selected, string tenantId)
    {
        var selectedNames = selected.Select(r => r.SchemaName).ToHashSet(StringComparer.Ordinal);
        var missing = selected
            .SelectMany(r => r.Requires.Where(required => !selectedNames.Contains(required)).Select(required => new ValidationFailure(r.SchemaName, required)))
            .ToList();

        var subset = analysis.Rows.Where(r => selectedNames.Contains(r.SchemaName)).ToList();
        var errors = subset.Count == analysis.Rows.Count
            ? []
            : (await _analyzer.ValidateDocumentsAsync(subset.Select(r => r.Document).ToList(), tenantId))
                .SelectMany((messages, i) => messages.Select(m => new ValidationFailure(subset[i].SchemaName, m)))
                .ToList();

        if (missing.Count > 0)
            return Error<ActionResponse>(SchemaImportErrorCode.DependencyNotSelected, 400, missing);
        return errors.Count > 0 ? Error<ActionResponse>(SchemaImportErrorCode.SelectionInvalid, 400, errors) : null;
    }

    /// <summary>Reads and parses the file, or the error response: 404, 413, or 400 for a file that is not a readable export.</summary>
    private async Task<(SchemaExportFile? File, ServiceResponse<T>? Error)> ReadFileAsync<T>(string fileId, CancellationToken cancellationToken)
    {
        if (_fileReader is null)
            throw new InvalidOperationException("The schema import file reader is not registered.");
        byte[] bytes;
        try
        {
            bytes = await _fileReader.ReadAsync(fileId, cancellationToken);
        }
        catch (SchemaImportFileException ex)
        {
            return (null, Error<T>(ex.Code, ex.StatusCode));
        }

        try
        {
            var file = SchemaExchangeCodec.Read(bytes);
            if (SchemaImportAnalyzer.HasNullEntries(file))
                throw new InvalidOperationException("The file has null entries.");
            SchemaImportAnalyzer.Prepare(file);
            return (file, null);
        }
        catch (SchemaImportValidationException ex) when (ex.Errors.Count == 1 && ex.Errors[0] == SchemaExchangeCodec.ChangedAfterExport)
        {
            return (null, Error<T>(SchemaImportErrorCode.ContentHashMismatch, 400, [new ValidationFailure("ContentHash", SchemaExchangeCodec.ChangedAfterExport)]));
        }
        catch (SchemaImportValidationException ex)
        {
            return (null, Error<T>(SchemaImportErrorCode.InvalidFile, 400, ex.Errors.Select(e => new ValidationFailure("File", e)).ToList()));
        }
        catch (InvalidOperationException)
        {
            // Not JSON or not the export shape; the parser's text is not returned.
            return (null, Error<T>(SchemaImportErrorCode.InvalidFile, 400, [new ValidationFailure("File", SchemaExchangeCodec.NotAnExportFile)]));
        }
    }

    private static string CallerTenantId()
    {
        var tenantId = BlocksContext.GetContext()?.TenantId ?? string.Empty;
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        return tenantId;
    }

    private static ServiceResponse<T> FileIdMissing<T>() =>
        Error<T>(FileIdRequired, 400, [new ValidationFailure(nameof(ImportSchemaRequest.FileId), FileIdRequired)]);

    /// <summary>An error with its code as Message and the status set explicitly (SetErrorMessage alone leaves 0).</summary>
    private static ServiceResponse<T> Error<T>(string code, int status, List<ValidationFailure>? errors = null) =>
        new ServiceResponse<T>().SetErrors(errors ?? [], status).SetErrorMessage(code);
}
