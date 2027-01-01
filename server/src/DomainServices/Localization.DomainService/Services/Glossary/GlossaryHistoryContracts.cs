using Localization.DomainService.Repositories;

namespace Localization.DomainService.Services
{
    /// <summary>The query of <c>GET Glossary/History</c>.</summary>
    public class GetGlossaryHistoryRequest
    {
        public const int MaxPageSize = 50;
        public const int DefaultPageSize = 20;
        private const int _maxEchoedActionLength = 50;

        public const string PageSizeField = "PageSize";
        public const string ActionsField = "Actions";
        public const string CreateDateField = "CreateDate";
        public const string PageSizeMessage = "PageSize must be between 1 and 50, and PageNumber 0 or more.";
        public const string FromAfterToMessage = "From must be on or before To.";

        /// <summary>When given, only that term (it may be deleted).</summary>
        public string? GlossaryId { get; set; }
        /// <summary>Each in the action set, any letter case; all actions when omitted.</summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "Bound from the query string.")]
        public IList<string>? Actions { get; set; }
        public string? UserId { get; set; }
        /// <summary>Only entries whose changed fields contain status (Created entries always do).</summary>
        public bool StatusChangesOnly { get; set; }
        /// <summary>Inclusive, UTC.</summary>
        public DateTime? From { get; set; }
        /// <summary>Inclusive, UTC.</summary>
        public DateTime? To { get; set; }
        /// <summary>Zero-based, like <c>Glossary/Gets</c>.</summary>
        public int PageNumber { get; set; }
        public int PageSize { get; set; } = DefaultPageSize;

        public static string UnknownActionMessage(string value)
        {
            var trimmed = (value ?? string.Empty).Trim();
            if (trimmed.Length > _maxEchoedActionLength) trimmed = trimmed[.._maxEchoedActionLength];
            return $"Unknown action: {trimmed}.";
        }

        /// <summary>
        /// The errors of the request (empty when valid) and, when valid, the query to run: actions in their stored
        /// spelling, dates in UTC.
        /// </summary>
        public Dictionary<string, string> Validate(out GlossaryHistoryQuery? query)
        {
            query = null;
            var errors = new Dictionary<string, string>();
            if (PageSize < 1 || PageSize > MaxPageSize || PageNumber < 0)
                errors[PageSizeField] = PageSizeMessage;

            var actions = new List<string>();
            foreach (var value in (Actions ?? Array.Empty<string>()).Where(a => !string.IsNullOrWhiteSpace(a)))
            {
                var action = GlossaryHistoryActions.Parse(value);
                if (action == null)
                {
                    errors[ActionsField] = UnknownActionMessage(value);
                    break;
                }
                if (!actions.Contains(action, StringComparer.Ordinal)) actions.Add(action);
            }

            var from = From.HasValue ? ToUtc(From.Value) : (DateTime?)null;
            var to = To.HasValue ? ToUtc(To.Value) : (DateTime?)null;
            if (from.HasValue && to.HasValue && from.Value > to.Value)
                errors[CreateDateField] = FromAfterToMessage;

            if (errors.Count > 0) return errors;

            query = new GlossaryHistoryQuery
            {
                GlossaryId = string.IsNullOrWhiteSpace(GlossaryId) ? null : GlossaryId.Trim(),
                Actions = actions,
                UserId = string.IsNullOrWhiteSpace(UserId) ? null : UserId.Trim(),
                StatusChangesOnly = StatusChangesOnly,
                From = from,
                To = to,
                PageNumber = PageNumber,
                PageSize = PageSize
            };
            return errors;
        }

        /// <summary>A time without a zone is taken as UTC; a local time is converted.</summary>
        private static DateTime ToUtc(DateTime value) => value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
    }

    /// <summary>The body of <c>POST Glossary/Restore</c>.</summary>
    public class RestoreGlossaryRequest
    {
        /// <summary>The history entry whose after state is restored.</summary>
        public string? HistoryItemId { get; set; }
        /// <summary>The term's current version, as <c>Glossary/Get</c> returns it.</summary>
        public int? Version { get; set; }
    }

    /// <summary>The 200 response of <c>GET Glossary/History</c>.</summary>
    public class GetGlossaryHistoryResponse
    {
        public long TotalCount { get; set; }
        /// <summary>Only when the request names a glossary: who last moved it to Approved, or null.</summary>
        public GlossaryApproval? LastApproval { get; set; }
        public IReadOnlyList<GlossaryHistoryItem> Items { get; set; } = Array.Empty<GlossaryHistoryItem>();
    }

    public class GlossaryApproval
    {
        public string? UserId { get; set; }
        public string UserName { get; set; } = "";
        public DateTime Date { get; set; }
        public string HistoryItemId { get; set; } = "";
    }

    /// <summary>One history entry as the API returns it: field changes, not snapshots.</summary>
    public class GlossaryHistoryItem
    {
        public string ItemId { get; set; } = "";
        public string GlossaryId { get; set; } = "";
        public string? GlossaryName { get; set; }
        /// <summary>created | updated | restored | deleted | moduleAdded | moduleRemoved.</summary>
        public string Action { get; set; } = "";
        /// <summary>save | import | restore | delete | moduleTagging | moduleDeleted.</summary>
        public string Source { get; set; } = "";
        public string OperationId { get; set; } = "";
        public string? UserId { get; set; }
        public string UserName { get; set; } = "";
        public DateTime CreateDate { get; set; }
        public int? VersionBefore { get; set; }
        public int? VersionAfter { get; set; }
        public string? ModuleId { get; set; }
        public string? RestoredFromId { get; set; }
        public long? AffectedKeyCount { get; set; }
        /// <summary>Not Deleted, has an after version, and the term still exists.</summary>
        public bool IsRestorable { get; set; }
        public IReadOnlyList<GlossaryHistoryChange> Changes { get; set; } = Array.Empty<GlossaryHistoryChange>();
    }

    /// <summary>A changed field; values are string arrays ([] when empty, booleans "true"/"false").</summary>
    public class GlossaryHistoryChange
    {
        public string Field { get; set; } = "";
        public IReadOnlyList<string> Before { get; set; } = Array.Empty<string>();
        public IReadOnlyList<string> After { get; set; } = Array.Empty<string>();
    }

    public enum RestoreGlossaryOutcome
    {
        Restored,
        /// <summary>The history entry is not in the caller's tenant (404).</summary>
        NotFound,
        /// <summary>The request or the restore was refused (400).</summary>
        Invalid
    }

    public sealed record RestoreGlossaryResult(RestoreGlossaryOutcome Outcome, IReadOnlyDictionary<string, string> Errors)
    {
        public static RestoreGlossaryResult Restored() => new(RestoreGlossaryOutcome.Restored, new Dictionary<string, string>());
    }
}
