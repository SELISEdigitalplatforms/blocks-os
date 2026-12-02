using System.Text.Json;

namespace DataGateway.Rest.Batch;

/// <summary>What one batch operation does: <c>insert</c>, <c>update</c>, <c>upsert</c> or <c>delete</c> (exactly so in the body).</summary>
internal enum BatchOperationKind
{
    Insert,
    Update,
    Upsert,
    Delete,
}

/// <summary>A batch as the structure check accepted it (data gateway batch spec §6.2): the mode and the operations in order.</summary>
internal sealed record BatchRequest(bool Atomic, bool StopOnError, IReadOnlyList<BatchOperation> Operations);

/// <summary>
/// One operation of a batch. <see cref="Where"/>, <see cref="ItemId"/> and <see cref="Input"/> are kept as sent
/// (<c>$ref</c> objects included); they are read with the single routes' readers when the operation runs, after the
/// access gate, so nothing about the schema's fields is checked before it.
/// </summary>
internal sealed record BatchOperation(
    int Index,
    string? Id,
    BatchOperationKind Kind,
    string Schema,
    JsonElement? Where,
    JsonElement? ItemId,
    JsonElement? Input,
    bool HardDelete)
{
    /// <summary>An insert of a JSON array: an insert of many records, answered with <c>itemIds</c>.</summary>
    public bool IsArrayInsert => Kind == BatchOperationKind.Insert && Input is { ValueKind: JsonValueKind.Array };

    /// <summary>The operation's name as the body spells it.</summary>
    public string Op => NameOf(Kind);

    /// <summary>The single route this operation runs as: its access levels, policy operations and log name.</summary>
    public RestOperation RestOperation => Kind switch
    {
        BatchOperationKind.Insert => IsArrayInsert ? RestOperation.InsertMany : RestOperation.Insert,
        BatchOperationKind.Update => RestOperation.UpdateMany,
        BatchOperationKind.Upsert => RestOperation.Upsert,
        _ => RestOperation.DeleteMany,
    };

    public static string NameOf(BatchOperationKind kind) => kind switch
    {
        BatchOperationKind.Insert => "insert",
        BatchOperationKind.Update => "update",
        BatchOperationKind.Upsert => "upsert",
        _ => "delete",
    };
}
