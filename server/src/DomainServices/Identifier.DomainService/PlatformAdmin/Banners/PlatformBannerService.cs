using Blocks.Genesis;
using MongoDB.Driver;

namespace Identifier.DomainService.PlatformAdmin.Banners
{
    public interface IPlatformBannerService
    {
        /// <summary>Every banner in list order, with its status; no details texts. Authorization is the caller's job.</summary>
        Task<GetPlatformBannersResponse> ListAsync(CancellationToken cancellationToken = default);

        /// <summary>One banner with every field; not found for an unknown or empty id.</summary>
        Task<PlatformBannerResponse> GetAsync(string? id, CancellationToken cancellationToken = default);

        /// <summary>
        /// Creates a banner at the top of the list (version 1; every other banner moves down one), or updates one whose
        /// stored version is still the request's (version + 1, order kept). Nothing is stored when a rule is broken.
        /// </summary>
        Task<PlatformBannerResponse> SaveAsync(SavePlatformBannerRequest request, CancellationToken cancellationToken = default);

        /// <summary>Deletes the banner for good; the banners below it move up one.</summary>
        Task<PlatformBannerCommandResponse> DeleteAsync(string? id, CancellationToken cancellationToken = default);

        /// <summary>Puts the banners in the given order, which must name every banner exactly once. Versions are kept.</summary>
        Task<PlatformBannerCommandResponse> ReorderAsync(ReorderPlatformBannersRequest request, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// The platform admin's banners, in the root database's <c>PlatformBanners</c> collection. Writes on one Api instance
    /// run one at a time, and each ends by renumbering the list 0..n-1 (by order, newest first on a tie), so writes from
    /// several instances at once can leave no gap or duplicate behind for long. Each write clears this instance's
    /// live-banner cache.
    /// </summary>
    public sealed class PlatformBannerService : IPlatformBannerService
    {
        public const string CollectionName = "PlatformBanners";

        internal const string IdField = "Id";
        internal const string IdsField = "Ids";
        internal const string NameField = "Name";
        internal const string MessageField = "Message";
        internal const string TypeField = "Type";
        internal const string AppsField = "Apps";
        internal const string EndsAtField = "EndsAt";
        internal const string ReopenAfterHoursField = "ReopenAfterHours";
        internal const string VersionField = "Version";
        internal const string BannersField = "Banners";
        internal const string LinkTextField = "Details.LinkText";
        internal const string TitleField = "Details.Title";
        internal const string ContentField = "Details.Content";

        internal const string NotFoundMessage = "Banner not found.";
        internal const string VersionConflictMessage = "The banner was changed by someone else.";
        internal const string IdsConflictMessage = "The list of banners has changed.";
        internal const string CapMessage = "There are already 100 banners, the most allowed.";

        /// <summary>The list order: position, then the newest first, so two banners on one position still list the same way.</summary>
        internal static readonly SortDefinition<PlatformBanner> ListOrder =
            Builders<PlatformBanner>.Sort.Ascending(b => b.Order).Descending(b => b.CreatedDate);

        private static readonly SemaphoreSlim _writeLock = new(1, 1);

        private readonly IDbContextProvider _dbContextProvider;
        private readonly IBlocksSecret _blocksSecret;
        private readonly IActivePlatformBannerService _activeBanners;
        private readonly TimeProvider _timeProvider;

        public PlatformBannerService(
            IDbContextProvider dbContextProvider,
            IBlocksSecret blocksSecret,
            IActivePlatformBannerService activeBanners,
            TimeProvider timeProvider)
        {
            _dbContextProvider = dbContextProvider;
            _blocksSecret = blocksSecret;
            _activeBanners = activeBanners;
            _timeProvider = timeProvider;
        }

        private IMongoCollection<PlatformBanner> Banners => _dbContextProvider
            .GetDatabase(_blocksSecret.DatabaseConnectionString, _blocksSecret.RootDatabaseName)
            .GetCollection<PlatformBanner>(CollectionName);

        private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

        private static FilterDefinition<PlatformBanner> ById(string id) => Builders<PlatformBanner>.Filter.Eq(b => b.Id, id);

        public async Task<GetPlatformBannersResponse> ListAsync(CancellationToken cancellationToken = default)
        {
            // The details texts (up to 5,000 characters each) are never read for the list.
            var projection = Builders<PlatformBanner>.Projection
                .Exclude(b => b.Details!.LinkText)
                .Exclude(b => b.Details!.Title)
                .Exclude(b => b.Details!.Content);
            var banners = await Banners.Find(FilterDefinition<PlatformBanner>.Empty)
                .Sort(ListOrder)
                .Project<PlatformBanner>(projection)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var now = UtcNow;
            return new GetPlatformBannersResponse
            {
                IsSuccess = true,
                TotalCount = banners.Count,
                Banners = banners.Select(b => ToListItem(b, now)).ToList(),
            };
        }

        public async Task<PlatformBannerResponse> GetAsync(string? id, CancellationToken cancellationToken = default)
        {
            var banner = string.IsNullOrWhiteSpace(id)
                ? null
                : await Banners.Find(ById(id)).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            return banner is null ? Refused<PlatformBannerResponse>(PlatformBannerOutcome.NotFound, IdField, NotFoundMessage) : Found(banner);
        }

        public async Task<PlatformBannerResponse> SaveAsync(SavePlatformBannerRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            var errors = PlatformBannerValidation.Validate(request);
            if (errors.Count > 0)
            {
                return new PlatformBannerResponse { IsSuccess = false, Outcome = PlatformBannerOutcome.Invalid, Errors = errors };
            }

            await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var response = string.IsNullOrWhiteSpace(request.Id)
                    ? await CreateAsync(request, cancellationToken).ConfigureAwait(false)
                    : await UpdateAsync(request.Id.Trim(), request, cancellationToken).ConfigureAwait(false);
                if (response.Outcome == PlatformBannerOutcome.Ok)
                {
                    _activeBanners.ClearCache();
                }

                return response;
            }
            finally
            {
                _writeLock.Release();
            }
        }

        private async Task<PlatformBannerResponse> CreateAsync(SavePlatformBannerRequest request, CancellationToken cancellationToken)
        {
            var banners = Banners;
            var count = await banners.CountDocumentsAsync(FilterDefinition<PlatformBanner>.Empty, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (count >= PlatformBannerLimits.MaxBanners)
            {
                return Refused<PlatformBannerResponse>(PlatformBannerOutcome.Invalid, BannersField, CapMessage);
            }

            var now = UtcNow;
            var userId = CurrentUserId();
            var banner = PlatformBannerValidation.ToStored(request);
            banner.Id = Guid.NewGuid().ToString();
            banner.Order = 0;
            banner.Version = 1;
            banner.CreatedDate = now;
            banner.CreatedBy = userId;
            banner.LastUpdatedDate = now;
            banner.LastUpdatedBy = userId;

            // New banners go to the top (A3): everyone else moves down one first.
            await banners.UpdateManyAsync(FilterDefinition<PlatformBanner>.Empty, Builders<PlatformBanner>.Update.Inc(b => b.Order, 1), cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            await banners.InsertOneAsync(banner, cancellationToken: cancellationToken).ConfigureAwait(false);
            await NormalizeOrderAsync(banners, cancellationToken).ConfigureAwait(false);

            return await GetAsync(banner.Id, cancellationToken).ConfigureAwait(false);
        }

        private async Task<PlatformBannerResponse> UpdateAsync(string id, SavePlatformBannerRequest request, CancellationToken cancellationToken)
        {
            var banners = Banners;
            var values = PlatformBannerValidation.ToStored(request);
            var update = Builders<PlatformBanner>.Update
                .Set(b => b.Name, values.Name)
                .Set(b => b.Message, values.Message)
                .Set(b => b.Type, values.Type)
                .Set(b => b.IsClosable, values.IsClosable)
                .Set(b => b.ReopenAfterHours, values.ReopenAfterHours)
                .Set(b => b.AllApps, values.AllApps)
                .Set(b => b.Apps, values.Apps)
                .Set(b => b.StartsAt, values.StartsAt)
                .Set(b => b.EndsAt, values.EndsAt)
                .Set(b => b.IsEnabled, values.IsEnabled)
                .Set(b => b.Details, values.Details)
                .Inc(b => b.Version, 1)
                .Set(b => b.LastUpdatedDate, UtcNow)
                .Set(b => b.LastUpdatedBy, CurrentUserId());

            // Only the version that was read may be saved over; anything else is someone else's newer change.
            var filter = Builders<PlatformBanner>.Filter.And(ById(id), Builders<PlatformBanner>.Filter.Eq(b => b.Version, request.Version));
            var result = await banners.UpdateOneAsync(filter, update, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (result.MatchedCount == 0)
            {
                var exists = await banners.CountDocumentsAsync(ById(id), cancellationToken: cancellationToken).ConfigureAwait(false) > 0;
                return exists
                    ? Refused<PlatformBannerResponse>(PlatformBannerOutcome.Conflict, VersionField, VersionConflictMessage)
                    : Refused<PlatformBannerResponse>(PlatformBannerOutcome.NotFound, IdField, NotFoundMessage);
            }

            return await GetAsync(id, cancellationToken).ConfigureAwait(false);
        }

        public async Task<PlatformBannerCommandResponse> DeleteAsync(string? id, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return Refused<PlatformBannerCommandResponse>(PlatformBannerOutcome.NotFound, IdField, NotFoundMessage);
            }

            await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var banners = Banners;
                var deleted = await banners.FindOneAndDeleteAsync(ById(id.Trim()), cancellationToken: cancellationToken).ConfigureAwait(false);
                if (deleted is null)
                {
                    return Refused<PlatformBannerCommandResponse>(PlatformBannerOutcome.NotFound, IdField, NotFoundMessage);
                }

                await banners.UpdateManyAsync(
                    Builders<PlatformBanner>.Filter.Gt(b => b.Order, deleted.Order),
                    Builders<PlatformBanner>.Update.Inc(b => b.Order, -1),
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                await NormalizeOrderAsync(banners, cancellationToken).ConfigureAwait(false);
                _activeBanners.ClearCache();
                return Done();
            }
            finally
            {
                _writeLock.Release();
            }
        }

        public async Task<PlatformBannerCommandResponse> ReorderAsync(ReorderPlatformBannersRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            var ids = request.Ids ?? [];

            await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var banners = Banners;
                var current = await banners.Find(FilterDefinition<PlatformBanner>.Empty)
                    .Project(b => b.Id)
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);

                // Exactly the current set, each once: a missing, extra, unknown or repeated id means the admin's list is stale.
                var sameSet = ids.Count == current.Count
                    && ids.Distinct(StringComparer.Ordinal).Count() == ids.Count
                    && ids.All(id => current.Contains(id, StringComparer.Ordinal));
                if (!sameSet)
                {
                    return Refused<PlatformBannerCommandResponse>(PlatformBannerOutcome.Conflict, IdsField, IdsConflictMessage);
                }

                if (ids.Count > 0)
                {
                    var writes = ids.Select((id, index) => new UpdateOneModel<PlatformBanner>(ById(id), Builders<PlatformBanner>.Update.Set(b => b.Order, index)));
                    await banners.BulkWriteAsync(writes, cancellationToken: cancellationToken).ConfigureAwait(false);
                }

                await NormalizeOrderAsync(banners, cancellationToken).ConfigureAwait(false);
                _activeBanners.ClearCache();
                return Done();
            }
            finally
            {
                _writeLock.Release();
            }
        }

        /// <summary>
        /// Rewrites <c>Order</c> to 0..n-1 where it is not, keeping the current order (ties: newest first). Only needed
        /// when another instance wrote at the same time; otherwise it changes nothing.
        /// </summary>
        private static async Task NormalizeOrderAsync(IMongoCollection<PlatformBanner> banners, CancellationToken cancellationToken)
        {
            var positions = await banners.Find(FilterDefinition<PlatformBanner>.Empty)
                .Sort(ListOrder)
                .Project(b => new { b.Id, b.Order })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var writes = positions
                .Select((banner, index) => (banner, index))
                .Where(p => p.banner.Order != p.index)
                .Select(p => new UpdateOneModel<PlatformBanner>(ById(p.banner.Id), Builders<PlatformBanner>.Update.Set(b => b.Order, p.index)))
                .ToList();
            if (writes.Count > 0)
            {
                await banners.BulkWriteAsync(writes, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
        }

        private static string CurrentUserId() => BlocksContext.GetContext()?.UserId ?? string.Empty;

        private static T Refused<T>(PlatformBannerOutcome outcome, string field, string message) where T : PlatformBannerCommandResponse, new() => new()
        {
            IsSuccess = false,
            Outcome = outcome,
            Errors = new Dictionary<string, string> { [field] = message },
        };

        private static PlatformBannerCommandResponse Done() => new() { IsSuccess = true, Outcome = PlatformBannerOutcome.Ok };

        private PlatformBannerResponse Found(PlatformBanner banner) => new()
        {
            IsSuccess = true,
            Outcome = PlatformBannerOutcome.Ok,
            Banner = ToItem(banner, UtcNow),
        };

        internal static PlatformBannerDetailsItem? ToDetailsItem(PlatformBannerDetails? details) => details is null
            ? null
            : new PlatformBannerDetailsItem { LinkText = details.LinkText, Title = details.Title, Content = details.Content, AutoOpen = details.AutoOpen };

        private static PlatformBannerListItem ToListItem(PlatformBanner banner, DateTime now) => new()
        {
            Id = banner.Id,
            Name = banner.Name,
            Message = banner.Message,
            Type = banner.Type.ToString(),
            IsClosable = banner.IsClosable,
            ReopenAfterHours = banner.ReopenAfterHours,
            AllApps = banner.AllApps,
            Apps = banner.Apps,
            StartsAt = banner.StartsAt,
            EndsAt = banner.EndsAt,
            IsEnabled = banner.IsEnabled,
            HasDetails = banner.Details is not null,
            AutoOpen = banner.Details?.AutoOpen == true,
            Order = banner.Order,
            Version = banner.Version,
            Status = banner.StatusAt(now).ToString(),
            LastUpdatedDate = banner.LastUpdatedDate,
        };

        private static PlatformBannerItem ToItem(PlatformBanner banner, DateTime now) => new()
        {
            Id = banner.Id,
            Name = banner.Name,
            Message = banner.Message,
            Type = banner.Type.ToString(),
            IsClosable = banner.IsClosable,
            ReopenAfterHours = banner.ReopenAfterHours,
            AllApps = banner.AllApps,
            Apps = banner.Apps,
            StartsAt = banner.StartsAt,
            EndsAt = banner.EndsAt,
            IsEnabled = banner.IsEnabled,
            Details = ToDetailsItem(banner.Details),
            Order = banner.Order,
            Version = banner.Version,
            Status = banner.StatusAt(now).ToString(),
            CreatedDate = banner.CreatedDate,
            LastUpdatedDate = banner.LastUpdatedDate,
        };
    }

    /// <summary>The §6.2 rules of a save, and the stored values (trimmed, apps cleared for all apps, dates in UTC).</summary>
    internal static class PlatformBannerValidation
    {
        // CR, LF, NEL and the Unicode line and paragraph separators: anything that would break the one-line strip.
        private static readonly char[] _lineBreaks = ['\r', '\n', '\u0085', '\u2028', '\u2029'];
        private static readonly string _typeError = "Type must be one of: " + string.Join(", ", Enum.GetNames<PlatformBannerType>()) + ".";
        private static readonly string _appsError = "Pick 1 to 6 different apps from: " + string.Join(", ", PlatformBannerApps.All) + ".";

        public static Dictionary<string, string> Validate(SavePlatformBannerRequest request)
        {
            var errors = new Dictionary<string, string>();
            ValidateTexts(request, errors);
            if (!TryParseType(request.Type, out _))
            {
                errors[PlatformBannerService.TypeField] = _typeError;
            }

            if (!request.AllApps && !AreValidApps(request.Apps))
            {
                errors[PlatformBannerService.AppsField] = _appsError;
            }

            var startsAt = ToUtc(request.StartsAt);
            var endsAt = ToUtc(request.EndsAt);
            if (startsAt is not null && endsAt is not null && endsAt <= startsAt)
            {
                errors[PlatformBannerService.EndsAtField] = "The end must be after the start.";
            }

            if (request.IsClosable && request.ReopenAfterHours is (< PlatformBannerLimits.MinReopenAfterHours or > PlatformBannerLimits.MaxReopenAfterHours))
            {
                errors[PlatformBannerService.ReopenAfterHoursField] = "Show again after must be 1 to 720 hours, or empty.";
            }

            if (request.Details is not null)
            {
                ValidateDetails(request.Details, errors);
            }

            if (!string.IsNullOrWhiteSpace(request.Id) && request.Version is null)
            {
                errors[PlatformBannerService.VersionField] = "Version is required to update a banner.";
            }

            return errors;
        }

        private static void ValidateTexts(SavePlatformBannerRequest request, Dictionary<string, string> errors)
        {
            var name = request.Name?.Trim() ?? string.Empty;
            if (name.Length == 0 || name.Length > PlatformBannerLimits.MaxNameLength)
            {
                errors[PlatformBannerService.NameField] = "Name is required (at most 80 characters).";
            }

            // Line breaks are refused before trimming: the banner is one line, and a break is never silently dropped.
            var message = request.Message ?? string.Empty;
            if (message.IndexOfAny(_lineBreaks) >= 0)
            {
                errors[PlatformBannerService.MessageField] = "Message must be one line, without line breaks.";
            }
            else if (message.Trim().Length == 0 || message.Trim().Length > PlatformBannerLimits.MaxMessageLength)
            {
                errors[PlatformBannerService.MessageField] = "Message is required (at most 280 characters).";
            }
        }

        private static void ValidateDetails(PlatformBannerDetailsRequest details, Dictionary<string, string> errors)
        {
            if ((details.LinkText?.Trim().Length ?? 0) > PlatformBannerLimits.MaxLinkTextLength)
            {
                errors[PlatformBannerService.LinkTextField] = "Link text must be at most 24 characters.";
            }

            var title = details.Title?.Trim() ?? string.Empty;
            if (title.Length == 0 || title.Length > PlatformBannerLimits.MaxTitleLength)
            {
                errors[PlatformBannerService.TitleField] = "Title is required (at most 100 characters).";
            }

            if ((details.Content?.Length ?? 0) > PlatformBannerLimits.MaxContentLength)
            {
                errors[PlatformBannerService.ContentField] = "Content must be at most 5,000 characters.";
            }
        }

        private static bool AreValidApps(List<string>? apps) =>
            apps is { Count: > 0 }
            && apps.Count <= PlatformBannerApps.All.Count
            && apps.Distinct(StringComparer.Ordinal).Count() == apps.Count
            && apps.All(PlatformBannerApps.IsKnown);

        /// <summary>Exact names only ("Info", not "info" or "0"), as the API documents them.</summary>
        private static bool TryParseType(string? value, out PlatformBannerType type)
        {
            type = PlatformBannerType.Info;
            return value is not null
                && Enum.GetNames<PlatformBannerType>().Contains(value, StringComparer.Ordinal)
                && Enum.TryParse(value, out type);
        }

        /// <summary>A value without a zone is taken as UTC; a local one (sent with an offset) is converted.</summary>
        public static DateTime? ToUtc(DateTime? value) => value?.Kind switch
        {
            null => null,
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.Value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value.Value, DateTimeKind.Utc),
        };

        /// <summary>The stored values of a valid request (no id, order, version or audit field).</summary>
        public static PlatformBanner ToStored(SavePlatformBannerRequest request)
        {
            TryParseType(request.Type, out var type);
            return new PlatformBanner
            {
                Name = request.Name!.Trim(),
                Message = request.Message!.Trim(),
                Type = type,
                IsClosable = request.IsClosable,
                ReopenAfterHours = request.IsClosable ? request.ReopenAfterHours : null,
                AllApps = request.AllApps,
                Apps = request.AllApps ? [] : [.. request.Apps!],
                StartsAt = ToUtc(request.StartsAt),
                EndsAt = ToUtc(request.EndsAt),
                IsEnabled = request.IsEnabled,
                Details = request.Details is null
                    ? null
                    : new PlatformBannerDetails
                    {
                        LinkText = request.Details.LinkText?.Trim() ?? string.Empty,
                        Title = request.Details.Title!.Trim(),
                        // Markdown: leading spaces and blank lines matter, so it is stored exactly as written.
                        Content = request.Details.Content ?? string.Empty,
                        AutoOpen = request.Details.AutoOpen,
                    },
            };
        }
    }
}
