using Blocks.Genesis;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;

namespace Identifier.DomainService.PlatformAdmin.Banners
{
    public interface IActivePlatformBannerService
    {
        /// <summary>
        /// The live banners of one app (§6.1): on, targeting it or all apps, between start and end at the server's UTC
        /// now, in list order, at most <see cref="PlatformBannerLimits.MaxActivePerApp"/>. Any signed-in caller may ask,
        /// whatever their tenant, so the answer holds no admin-only field. Never fails because of the database: a read
        /// that fails answers an empty list.
        /// </summary>
        Task<GetActivePlatformBannersResponse> GetActiveAsync(string? service, CancellationToken cancellationToken = default);

        /// <summary>Drops this instance's cached list, so the next request reads the database. Called after every admin write.</summary>
        void ClearCache();
    }

    /// <summary>
    /// Every signed-in client of every app asks this, so the enabled banners are read from the root database at most once
    /// per <see cref="CacheLifetime"/> per Api instance and kept in <see cref="IMemoryCache"/>. The service and start/end
    /// filter run on every request against that list, so a start or end takes effect on the next request; only an edit
    /// waits for the cache, and on this instance not even that (<see cref="ClearCache"/>). Other instances see it within
    /// <see cref="CacheLifetime"/>.
    /// </summary>
    public sealed partial class ActivePlatformBannerService : IActivePlatformBannerService
    {
        internal const string CacheKey = "platform-admin::banners::active";
        internal const string ServiceField = "Service";
        internal static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(30);

        private static readonly string _serviceError = "Service must be one of: " + string.Join(", ", PlatformBannerApps.All) + ".";

        // One read at a time per instance: requests that arrive while the list is being read wait for it instead of
        // reading too.
        private static readonly SemaphoreSlim _readLock = new(1, 1);

        // Bumped by ClearCache. A read that started before a clear may have seen the old data, so it is answered but
        // not cached.
        private static long _generation;

        private readonly IDbContextProvider _dbContextProvider;
        private readonly IBlocksSecret _blocksSecret;
        private readonly IMemoryCache _cache;
        private readonly TimeProvider _timeProvider;
        private readonly ILogger<ActivePlatformBannerService> _logger;

        public ActivePlatformBannerService(
            IDbContextProvider dbContextProvider,
            IBlocksSecret blocksSecret,
            IMemoryCache cache,
            TimeProvider timeProvider,
            ILogger<ActivePlatformBannerService> logger)
        {
            _dbContextProvider = dbContextProvider;
            _blocksSecret = blocksSecret;
            _cache = cache;
            _timeProvider = timeProvider;
            _logger = logger;
        }

        public async Task<GetActivePlatformBannersResponse> GetActiveAsync(string? service, CancellationToken cancellationToken = default)
        {
            if (!PlatformBannerApps.IsKnown(service))
            {
                return new GetActivePlatformBannersResponse
                {
                    IsSuccess = false,
                    Outcome = PlatformBannerOutcome.Invalid,
                    Errors = new Dictionary<string, string> { [ServiceField] = _serviceError },
                };
            }

            var snapshot = await GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var banners = snapshot.Banners
                .Where(b => (b.AllApps || b.Apps.Contains(service!, StringComparer.Ordinal)) && b.StatusAt(now) == PlatformBannerStatus.Live)
                .Take(PlatformBannerLimits.MaxActivePerApp)
                .Select(ToActive)
                .ToList();

            return new GetActivePlatformBannersResponse { IsSuccess = true, Outcome = PlatformBannerOutcome.Ok, Banners = banners };
        }

        public void ClearCache()
        {
            Interlocked.Increment(ref _generation);
            _cache.Remove(CacheKey);
        }

        private bool TryGetFresh(out ActiveBannerSnapshot snapshot)
        {
            // A snapshot read before the last ClearCache is stale, even if it was cached after it.
            if (_cache.TryGetValue(CacheKey, out ActiveBannerSnapshot? cached) && cached is not null
                && cached.Generation == Interlocked.Read(ref _generation)
                && _timeProvider.GetUtcNow() - cached.ReadAt < CacheLifetime)
            {
                snapshot = cached;
                return true;
            }

            snapshot = ActiveBannerSnapshot.Empty;
            return false;
        }

        private async Task<ActiveBannerSnapshot> GetSnapshotAsync(CancellationToken cancellationToken)
        {
            if (TryGetFresh(out var snapshot))
            {
                return snapshot;
            }

            await _readLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (TryGetFresh(out snapshot))
                {
                    return snapshot;
                }

                var generation = Interlocked.Read(ref _generation);
                snapshot = await ReadAsync(generation, cancellationToken).ConfigureAwait(false);
                if (Interlocked.Read(ref _generation) == generation)
                {
                    // The expiry only frees memory; freshness is judged with the TimeProvider above.
                    _cache.Set(CacheKey, snapshot, CacheLifetime);
                }

                return snapshot;
            }
            finally
            {
                _readLock.Release();
            }
        }

        /// <summary>The enabled banners in list order. A failed read is the empty list, cached like any other.</summary>
        private async Task<ActiveBannerSnapshot> ReadAsync(long generation, CancellationToken cancellationToken)
        {
            var readAt = _timeProvider.GetUtcNow();
            try
            {
                var banners = await _dbContextProvider
                    .GetDatabase(_blocksSecret.DatabaseConnectionString, _blocksSecret.RootDatabaseName)
                    .GetCollection<PlatformBanner>(PlatformBannerService.CollectionName)
                    .Find(b => b.IsEnabled)
                    .Sort(PlatformBannerService.ListOrder)
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);
                return new ActiveBannerSnapshot(banners, readAt, generation);
            }
#pragma warning disable CA1031 // Users' apps must not fail because of the database: any read error is an empty list.
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
            {
                // The exception type only: its message could name a host or hold a connection string.
                LogReadFailed(_logger, ex.GetType().Name);
                // Timed from the failure, not the start: an unreachable database takes its whole server-selection
                // timeout to fail, and the next 30 s must not wait for it again.
                return new ActiveBannerSnapshot([], _timeProvider.GetUtcNow(), generation);
            }
        }

        private static ActivePlatformBanner ToActive(PlatformBanner banner) => new()
        {
            Id = banner.Id,
            Version = banner.Version,
            Type = banner.Type.ToString(),
            Message = banner.Message,
            IsClosable = banner.IsClosable,
            ReopenAfterHours = banner.ReopenAfterHours,
            Details = PlatformBannerService.ToDetailsItem(banner.Details),
        };

        [LoggerMessage(Level = LogLevel.Warning, Message = "Platform banners could not be read. ExceptionType={ExceptionType}")]
        private static partial void LogReadFailed(ILogger logger, string exceptionType);

        private sealed record ActiveBannerSnapshot(IReadOnlyList<PlatformBanner> Banners, DateTimeOffset ReadAt, long Generation)
        {
            public static readonly ActiveBannerSnapshot Empty = new([], DateTimeOffset.MinValue, -1);
        }
    }
}
