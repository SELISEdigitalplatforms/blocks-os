using System.Text.RegularExpressions;

namespace DataGateway.Rest.Batch;

/// <summary>
/// The item-id rule for the batch's own ids (<c>operations[].id</c>, a literal upsert <c>itemId</c>): 1 to 64 letters,
/// digits, '_' or '-', anchored with <c>\z</c> so a trailing line feed is refused (<c>$</c> would accept one). The
/// single routes keep their own pattern unchanged.
/// </summary>
internal static partial class BatchItemIds
{
    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,64}\z")]
    private static partial Regex Pattern();

    public static bool IsValid(string? itemId) => itemId is not null && Pattern().IsMatch(itemId);
}
