using Blocks.Genesis;
using Identifier.DomainService.PlatformAdmin.Banners;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Moq;

namespace Identifier.DomainService.Tests.PlatformAdmin
{
    /// <summary>A clock the test moves by hand.</summary>
    internal sealed class TestClock : TimeProvider
    {
        public TestClock(DateTimeOffset now) => Now = now;

        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;

        public void Advance(TimeSpan by) => Now += by;
    }

    /// <summary>
    /// Wraps the fixture's provider and counts the root database reads (<c>GetDatabase(connection, name)</c>), or throws
    /// from them to stand for a database that cannot be reached.
    /// </summary>
    internal sealed class CountingDbContextProvider : IDbContextProvider
    {
        private readonly IDbContextProvider _inner;
        private int _reads;

        public CountingDbContextProvider(IDbContextProvider inner) => _inner = inner;

        public int Reads => _reads;

        public bool Fail { get; set; }

        /// <summary>Runs before a failing read throws: a test advances its clock here, as a real timeout takes time.</summary>
        public Action? BeforeFail { get; set; }

        public IMongoDatabase GetDatabase(string tenantId) => _inner.GetDatabase(tenantId);

        public IMongoDatabase GetDatabase() => _inner.GetDatabase();

        public IMongoDatabase GetDatabase(string connectionString, string databaseName, bool isCacheRefreshed = false)
        {
            Interlocked.Increment(ref _reads);
            if (Fail)
            {
                BeforeFail?.Invoke();
                throw new TimeoutException("server db.internal:27017 is not reachable");
            }

            return _inner.GetDatabase(connectionString, databaseName, isCacheRefreshed);
        }

        public IMongoCollection<T> GetCollection<T>(string collectionName) => _inner.GetCollection<T>(collectionName);

        public IMongoCollection<T> GetCollection<T>(string tenantId, string collectionName) => _inner.GetCollection<T>(tenantId, collectionName);
    }

    /// <summary>Keeps every log entry with its level and rendered message.</summary>
    internal sealed class ListLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            Entries.Add((logLevel, formatter(state, exception), exception));
        }
    }

    internal static class PlatformBannerTestData
    {
        /// <summary>2026-12-10 12:00 UTC, the "now" of the spec's examples.</summary>
        public static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

        public static Mock<IBlocksSecret> Secret(string rootDatabaseName)
        {
            var secret = new Mock<IBlocksSecret>();
            secret.SetupGet(s => s.DatabaseConnectionString).Returns("mongodb://localhost:27017");
            secret.SetupGet(s => s.RootDatabaseName).Returns(rootDatabaseName);
            return secret;
        }

        /// <summary>A root database name of the test's own, so each test sees only its own banners.</summary>
        public static string NewRootDatabaseName() => "banners_" + Guid.NewGuid().ToString("N")[..12];

        public static SavePlatformBannerRequest Valid(string name = "January maintenance window") => new()
        {
            Name = name,
            Message = "Planned maintenance on Saturday 9 January.",
            Type = "Warning",
            IsClosable = true,
            AllApps = true,
            Apps = [],
            IsEnabled = false,
        };

        /// <summary>A stored banner, written straight to the collection (bypassing the service).</summary>
        public static PlatformBanner Stored(string id, int order, bool enabled = true, bool allApps = true, string[]? apps = null,
            DateTime? startsAt = null, DateTime? endsAt = null, PlatformBannerDetails? details = null) => new()
        {
            Id = id,
            Name = "Banner " + id,
            Message = "Message of " + id,
            Type = PlatformBannerType.Info,
            IsClosable = true,
            AllApps = allApps,
            Apps = apps?.ToList() ?? [],
            StartsAt = startsAt,
            EndsAt = endsAt,
            IsEnabled = enabled,
            Details = details,
            Order = order,
            Version = 1,
            CreatedDate = Now.UtcDateTime.AddDays(-1).AddMinutes(order),
            CreatedBy = "seed",
            LastUpdatedDate = Now.UtcDateTime.AddDays(-1),
            LastUpdatedBy = "seed",
        };
    }
}
