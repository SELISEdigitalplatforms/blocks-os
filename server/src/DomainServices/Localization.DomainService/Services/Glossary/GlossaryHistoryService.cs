using Localization.DomainService.Repositories;

namespace Localization.DomainService.Services
{
    /// <summary>Reads the glossary history and restores a term to a recorded version.</summary>
    public interface IGlossaryHistoryService
    {
        /// <summary>One page of a validated query (<see cref="GetGlossaryHistoryRequest.Validate"/>).</summary>
        Task<GetGlossaryHistoryResponse> GetHistoryAsync(GlossaryHistoryQuery query);

        Task<RestoreGlossaryResult> RestoreAsync(RestoreGlossaryRequest request);
    }

    public class GlossaryHistoryService : IGlossaryHistoryService
    {
        public const string SystemUserName = "System";
        public const string HistoryNotFoundMessage = "History entry not found.";
        public const string HistoryItemIdRequiredMessage = "HistoryItemId is required.";
        public const string VersionRequiredMessage = "Version is required.";

        private readonly IGlossaryHistoryRepository _historyRepository;
        private readonly IGlossaryRepository _glossaryRepository;
        private readonly IGlossaryManagementService _glossaryManagementService;

        public GlossaryHistoryService(IGlossaryHistoryRepository historyRepository,
                                      IGlossaryRepository glossaryRepository,
                                      IGlossaryManagementService glossaryManagementService)
        {
            _historyRepository = historyRepository;
            _glossaryRepository = glossaryRepository;
            _glossaryManagementService = glossaryManagementService;
        }

        public async Task<GetGlossaryHistoryResponse> GetHistoryAsync(GlossaryHistoryQuery query)
        {
            ArgumentNullException.ThrowIfNull(query);
            var pageTask = _historyRepository.QueryAsync(query);
            var approvalTask = string.IsNullOrEmpty(query.GlossaryId)
                ? Task.FromResult<GlossaryHistoryEntry?>(null)
                : _historyRepository.GetLastApprovalAsync(query.GlossaryId);
            var (entries, totalCount) = await pageTask.ConfigureAwait(false);
            var approval = await approvalTask.ConfigureAwait(false);

            // One $in read of the page's terms (at most PageSize ids) and one of its users.
            var restorableIds = entries.Where(CanRestore).Select(e => e.GlossaryId).Distinct(StringComparer.Ordinal).ToList();
            var existingTask = restorableIds.Count == 0
                ? Task.FromResult(new List<BlocksGlossary>())
                : _glossaryRepository.GetStoredByIdsAsync(restorableIds);
            var usersTask = _historyRepository.GetUsersAsync(entries.Select(e => e.UserId).Append(approval?.UserId));
            var existing = (await existingTask.ConfigureAwait(false)).Select(g => g.ItemId).ToHashSet(StringComparer.Ordinal);
            var users = await usersTask.ConfigureAwait(false);

            string UserName(string? userId)
            {
                if (string.IsNullOrEmpty(userId)) return SystemUserName;
                users.TryGetValue(userId, out var user);
                return RootUserLookup.DisplayName(user, userId) ?? userId;
            }

            return new GetGlossaryHistoryResponse
            {
                TotalCount = totalCount,
                LastApproval = approval == null ? null : new GlossaryApproval
                {
                    UserId = approval.UserId,
                    UserName = UserName(approval.UserId),
                    Date = approval.CreateDate,
                    HistoryItemId = approval.ItemId
                },
                Items = entries.Select(e => ToItem(e, UserName(e.UserId), CanRestore(e) && existing.Contains(e.GlossaryId))).ToList()
            };
        }

        public async Task<RestoreGlossaryResult> RestoreAsync(RestoreGlossaryRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            var errors = new Dictionary<string, string>();
            if (string.IsNullOrWhiteSpace(request.HistoryItemId))
                errors[GlossaryManagementService.HistoryItemIdField] = HistoryItemIdRequiredMessage;
            if (!request.Version.HasValue)
                errors[nameof(RestoreGlossaryRequest.Version)] = VersionRequiredMessage;
            if (errors.Count > 0) return new RestoreGlossaryResult(RestoreGlossaryOutcome.Invalid, errors);

            // Read from the caller's tenant database only, so an id of another tenant is not found.
            var entry = await _historyRepository.GetByIdAsync(request.HistoryItemId!.Trim()).ConfigureAwait(false);
            if (entry == null)
                return Invalid(RestoreGlossaryOutcome.NotFound, GlossaryManagementService.HistoryItemIdField, HistoryNotFoundMessage);
            if (!CanRestore(entry))
                return Invalid(RestoreGlossaryOutcome.Invalid, GlossaryManagementService.HistoryItemIdField, GlossaryManagementService.NoVersionToRestoreMessage);

            var saved = await _glossaryManagementService.RestoreGlossaryAsync(entry, request.Version!.Value).ConfigureAwait(false);
            if (saved.Success) return RestoreGlossaryResult.Restored();

            var failures = new Dictionary<string, string>();
            foreach (var failure in saved.ValidationErrors ?? Enumerable.Empty<FluentValidation.Results.ValidationFailure>())
                failures.TryAdd(string.IsNullOrEmpty(failure.PropertyName) ? "Error" : failure.PropertyName, failure.ErrorMessage);
            if (failures.Count == 0) failures["Error"] = string.IsNullOrEmpty(saved.ErrorMessage) ? GlossaryManagementService.SaveFailedMessage : saved.ErrorMessage;
            return new RestoreGlossaryResult(RestoreGlossaryOutcome.Invalid, failures);
        }

        private static bool CanRestore(GlossaryHistoryEntry entry) =>
            entry.After != null && !string.Equals(entry.Action, GlossaryHistoryActions.Deleted, StringComparison.Ordinal);

        private static RestoreGlossaryResult Invalid(RestoreGlossaryOutcome outcome, string field, string message) =>
            new(outcome, new Dictionary<string, string> { { field, message } });

        private static GlossaryHistoryItem ToItem(GlossaryHistoryEntry entry, string userName, bool isRestorable)
        {
            var recorded = entry.ChangedFields?.ToHashSet(StringComparer.Ordinal);
            var changes = GlossaryHistoryDiff.Diff(entry.Before, entry.After)
                .Where(c => recorded == null || recorded.Count == 0 || recorded.Contains(c.Field))
                .Select(c => new GlossaryHistoryChange { Field = c.Field, Before = c.Before, After = c.After })
                .ToList();

            return new GlossaryHistoryItem
            {
                ItemId = entry.ItemId,
                GlossaryId = entry.GlossaryId,
                GlossaryName = entry.GlossaryName,
                Action = ToWire(entry.Action),
                Source = ToWire(entry.Source),
                OperationId = entry.OperationId,
                UserId = entry.UserId,
                UserName = userName,
                CreateDate = entry.CreateDate,
                VersionBefore = entry.VersionBefore,
                VersionAfter = entry.VersionAfter,
                ModuleId = entry.ModuleId,
                RestoredFromId = entry.RestoredFromId,
                AffectedKeyCount = entry.AffectedKeyCount,
                IsRestorable = isRestorable,
                Changes = changes
            };
        }

        /// <summary>The stored PascalCase value in camelCase ("ModuleAdded" → "moduleAdded").</summary>
        internal static string ToWire(string? value) =>
            string.IsNullOrEmpty(value) ? string.Empty : char.ToLowerInvariant(value[0]) + value[1..];
    }
}
