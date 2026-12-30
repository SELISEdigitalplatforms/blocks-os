using Blocks.Notifications;
using DataGateway.DomainService.Models.Events;

namespace DataGateway.Rest.Import;

/// <summary>
/// The <c>data-import</c> notification (spec #385 §6.4): to the caller only, in the caller's tenant and organisation,
/// answered by the request's correlation id. PascalCase payload names as <c>schema-import</c> (T4); ids, counts and
/// error text only, never a value of the file.
/// </summary>
public static class DataImportNotification
{
    /// <summary>The built-in configuration (the root-tenant <c>notification-config:data-import</c> row).</summary>
    public const string Name = "data-import";

    /// <summary>The most errors one notification lists; <c>TotalErrorCount</c> counts them all.</summary>
    public const int MaxErrors = 50;

    /// <summary>The longest message an error carries.</summary>
    public const int MaxMessageLength = 300;

    public static BuiltInPayloadNotification For(DataImportEvent importEvent, DataImportOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(importEvent);
        ArgumentNullException.ThrowIfNull(outcome);
        return new BuiltInPayloadNotification(
            importEvent.CallerTenantId ?? string.Empty,
            Name,
            [importEvent.CallerUserId ?? string.Empty],
            Payload(importEvent, outcome),
            ResponseKey: importEvent.MessageCoRelationId,
            ResponseValue: outcome.IsSuccess.ToString(),
            OrganizationId: importEvent.CallerOrganizationId);
    }

    /// <summary>At most <see cref="MaxMessageLength"/> characters, never ending in half a surrogate pair.</summary>
    public static string Cut(string message)
    {
        if (message.Length <= MaxMessageLength)
            return message;
        var length = char.IsHighSurrogate(message[MaxMessageLength - 1]) ? MaxMessageLength - 1 : MaxMessageLength;
        return message[..length];
    }

    public static object Payload(DataImportEvent importEvent, DataImportOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(importEvent);
        ArgumentNullException.ThrowIfNull(outcome);
        var recordErrors = outcome.ErrorCode == DataImportCodes.ValidationFailed ? outcome.Errors : [];
        return new
        {
            outcome.IsSuccess,
            importEvent.SchemaName,
            importEvent.FileId,
            CorrelationId = importEvent.MessageCoRelationId,
            ImportedCount = outcome.IsSuccess ? outcome.ImportedCount : 0,
            SkippedCount = outcome.IsSuccess ? outcome.SkippedCount : 0,
            outcome.ErrorCode,
            TotalErrorCount = recordErrors.Count,
            Errors = recordErrors
                .OrderBy(e => e.Record ?? int.MaxValue)
                .Take(MaxErrors)
                .Select(e => new
                {
                    e.Record,
                    e.Field,
                    Message = Cut(e.Message),
                    e.ValidationType,
                })
                .ToArray(),
            title = outcome.IsSuccess ? "Data import finished" : "Data import failed",
            description = Description(importEvent.SchemaName, outcome),
        };
    }

    private static string Description(string schemaName, DataImportOutcome outcome)
    {
        if (!outcome.IsSuccess)
            return $"Nothing was imported into {schemaName}.";
        var imported = $"{outcome.ImportedCount} records imported into {schemaName}.";
        return outcome.SkippedCount > 0 ? $"{imported} {outcome.SkippedCount} already existed and were skipped." : imported;
    }
}
