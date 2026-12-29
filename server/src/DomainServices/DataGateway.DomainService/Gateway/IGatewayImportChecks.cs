using DataGateway.DomainService.Models;

namespace DataGateway.DomainService.Gateway;

/// <summary>
/// The checks a data import runs before it writes (spec #385 §6.3 step 6): every error of every record, each attributed
/// to its record, instead of the insert's first failure. Nothing is written. The insert itself
/// (<see cref="IGatewayDataEngine.InsertManyAsync"/>) still runs all of its own checks when the import writes.
/// </summary>
/// <remarks>
/// The records are the parsed inputs in file order; a null entry is a record that could not be read, which keeps its
/// position but is not checked (its read error is the record's error).
/// </remarks>
public interface IGatewayImportChecks
{
    /// <summary>
    /// For every record: the organisation rule and the validation rules of the values it has, with the schema's default
    /// values applied first, as the insert does (the records are changed). A field without a value is never an error,
    /// required or not. Then across the file the reference rules (ItemIds the file supplies count as existing, as in a
    /// batch), the unique fields and the supplied ItemIds (<see cref="CheckUniquenessAsync"/>).
    /// </summary>
    Task<IReadOnlyList<GatewayRecordError>> ValidateInsertsAsync(EntityModel entity, IReadOnlyList<Dictionary<string, object?>?> records);

    /// <summary>
    /// The unique fields and the supplied ItemIds only: a value of a unique field repeated in the file (every record
    /// holding it) or already stored, an ItemId repeated in the file (every repeat after the first) or already stored,
    /// soft-deleted records included. One query for the unique fields and one for the ItemIds.
    /// </summary>
    Task<IReadOnlyList<GatewayRecordError>> CheckUniquenessAsync(EntityModel entity, IReadOnlyList<Dictionary<string, object?>?> records);

    /// <summary>
    /// Those of <paramref name="itemIds"/> that are already stored, soft-deleted records included, whether stored as a
    /// string or as an ObjectId (the data export writes both as text). One query.
    /// </summary>
    Task<IReadOnlySet<string>> FindStoredItemIdsAsync(EntityModel entity, IReadOnlyCollection<string> itemIds);
}

/// <summary>
/// One record's error: its 0-based position in the file, the record-relative field path (null for the record as a
/// whole), the gateway's message without any item prefix, and the gateway's validation type.
/// </summary>
public sealed record GatewayRecordError(int Index, string? Field, string Message, string? ValidationType);
