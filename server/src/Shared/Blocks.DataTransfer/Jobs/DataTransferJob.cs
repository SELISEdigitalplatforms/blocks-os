using MongoDB.Bson.Serialization.Attributes;

namespace Blocks.DataTransfer.Jobs;

/// <summary>
/// One export or import (collection <c>DataTransferJobs</c>, tenant database). Owned by <see cref="UserId"/>. An import
/// keeps the stored file's id and hash, never its items. Choices, parameters and the import result are JSON strings, so their keys never become BSON field names.
/// No email, name, roles or permissions are stored.
/// </summary>
[BsonIgnoreExtraElements]
public sealed class DataTransferJob
{
    [BsonId]
    public string JobId { get; set; } = string.Empty;

    public string TenantId { get; set; } = string.Empty;

    public string UserId { get; set; } = string.Empty;

    public string Area { get; set; } = string.Empty;

    public string Kind { get; set; } = string.Empty;

    public string Status { get; set; } = TransferStatuses.Queued;

    public string? ReasonCode { get; set; }

    public string OriginalTenantId { get; set; } = string.Empty;

    public string? OrganizationId { get; set; }

    // ---- Export ----

    public string? ParametersJson { get; set; }

    public long? RequestedCount { get; set; }

    public long? ItemCount { get; set; }

    public string? FileId { get; set; }

    public string? FileName { get; set; }

    public string? ContentType { get; set; }

    public long? SizeInBytes { get; set; }

    // ---- Import ----

    public string? ImportFormat { get; set; }

    /// <summary>The import file in Storage, read again by the job.</summary>
    public string? ImportFileId { get; set; }

    /// <summary>SHA-256 of the file the preview read: a different file fails the job <c>FILE_CHANGED</c>.</summary>
    public string? ContentHash { get; set; }

    /// <summary>The <c>ImportRowChoice[]</c>.</summary>
    public string? ImportChoicesJson { get; set; }

    /// <summary>The <c>ImportResult</c>, set on <c>Done</c>.</summary>
    public string? ImportResultJson { get; set; }

    // ---- Times (UTC) ----

    [BsonDateTimeOptions(Kind = DateTimeKind.Utc)]
    public DateTime CreatedAt { get; set; }

    [BsonDateTimeOptions(Kind = DateTimeKind.Utc)]
    public DateTime? StartedAt { get; set; }

    [BsonDateTimeOptions(Kind = DateTimeKind.Utc)]
    public DateTime? FinishedAt { get; set; }
}
