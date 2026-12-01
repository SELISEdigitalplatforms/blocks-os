namespace DataGateway.DomainService.Models.Export;

/// <summary>
/// A schema export file as read by <see cref="Helpers.SchemaExchangeCodec.Read"/>. Version 2 is the object
/// <c>{ Format, SchemaVersion, ExportedAt, Options, ContentHash, Schemas }</c> every export writes; version 1 is the
/// bare <see cref="SchemaExportDocument"/> array written before it, which carries no options, hash or indexes.
/// </summary>
public sealed class SchemaExportFile
{
    /// <summary>The <c>Format</c> value of a version 2 file.</summary>
    public const string FormatName = "blocks.data.schema-export";

    /// <summary>The bare array written before the versioned object.</summary>
    public const int LegacyVersion = 1;

    /// <summary>The version this server writes and reads as an object.</summary>
    public const int CurrentVersion = 2;

    /// <summary><see cref="LegacyVersion"/> or <see cref="CurrentVersion"/>.</summary>
    public int SchemaVersion { get; init; }

    /// <summary>The parts the file carries (version 2 only; <see cref="SchemaExportOption.Schema"/> for a legacy file).</summary>
    public SchemaExportOption Options { get; init; }

    /// <summary>When the file was exported; null for a legacy file or when the file leaves it out.</summary>
    public DateTime? ExportedAt { get; init; }

    /// <summary>
    /// The version 2 content's hash, recomputed on reading (lower case), never taken from the file; null for a legacy
    /// file. It identifies the reviewed file at apply time; it is not a tamper check.
    /// </summary>
    public string? ContentHash { get; init; }

    public List<SchemaExportDocument> Schemas { get; init; } = [];

    public bool IsLegacy => SchemaVersion == LegacyVersion;
}
