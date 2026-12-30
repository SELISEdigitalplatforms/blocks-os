using Localization.DomainService.Shared.Entities;

namespace Localization.DomainService.Repositories
{
    /// <summary>The tenant's <c>GlossaryHistory</c> collection (insert and read only).</summary>
    public interface IGlossaryHistoryRepository
    {
        Task InsertAsync(GlossaryHistoryEntry entry);

        Task InsertManyAsync(IReadOnlyCollection<GlossaryHistoryEntry> entries);

        /// <summary>The entry with this id in the caller's tenant, or null.</summary>
        Task<GlossaryHistoryEntry?> GetByIdAsync(string itemId);

        /// <summary>One page, newest first (CreateDate, then ItemId, descending), and the total count of the filter.</summary>
        Task<(List<GlossaryHistoryEntry> Items, long TotalCount)> QueryAsync(GlossaryHistoryQuery query);

        /// <summary>
        /// The newest entry of the term that moved its status to approved (StatusAfter approved and StatusBefore not
        /// approved, Created included), or null.
        /// </summary>
        Task<GlossaryHistoryEntry?> GetLastApprovalAsync(string glossaryId);

        /// <summary>The root <c>Users</c> documents with these ids (one $in read); missing users are omitted.</summary>
        Task<Dictionary<string, User>> GetUsersAsync(IEnumerable<string?> userIds);
    }

    /// <summary>A validated history filter (see <see cref="Services.GetGlossaryHistoryRequest"/>).</summary>
    public sealed class GlossaryHistoryQuery
    {
        public string? GlossaryId { get; init; }
        /// <summary>Stored action spellings; null or empty means every action.</summary>
        public IReadOnlyCollection<string>? Actions { get; init; }
        public string? UserId { get; init; }
        public bool StatusChangesOnly { get; init; }
        public DateTime? From { get; init; }
        public DateTime? To { get; init; }
        public int PageNumber { get; init; }
        public int PageSize { get; init; } = 20;
    }
}
