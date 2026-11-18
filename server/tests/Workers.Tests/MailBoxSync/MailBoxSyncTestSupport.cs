using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Blocks.Distributed;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using Mail.DomainService.Entities;
using Mail.DomainService.MailboxSync;
using Mail.DomainService.Mails.Strategies;
using Mail.DomainService.Shared.Enums;
using MailKit.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MimeKit;
using MongoDB.Driver;
using Moq;
using StackExchange.Redis;
using Testcontainers.Redis;

namespace Workers.Tests.MailBoxSyncHost;

/// <summary>One Redis container for the MailBoxSync lock tests (they run one at a time: timing matters).</summary>
public sealed class MailBoxSyncRedisFixture : IAsyncLifetime
{
    public const string Image = "redis:7.4-alpine";

    public RedisContainer Container { get; } = new RedisBuilder(Image).Build();

    public string ConnectionString => Container.GetConnectionString();

    public Task InitializeAsync() => Container.StartAsync();

    public Task DisposeAsync() => Container.DisposeAsync().AsTask();
}

[CollectionDefinition(Name)]
public sealed class MailBoxSyncRedisCollection : ICollectionFixture<MailBoxSyncRedisFixture>
{
    public const string Name = "MailBoxSync redis";
}

/// <summary>
/// One worker replica's Redis: its own <see cref="ConnectionMultiplexer"/> (configured like Genesis <c>RedisClient</c>)
/// behind an <see cref="ICacheClient"/>, and the real <see cref="RedisDistributedLock"/> on it.
/// </summary>
internal sealed class RedisReplica : IAsyncDisposable
{
    private RedisReplica(ConnectionMultiplexer multiplexer)
    {
        Multiplexer = multiplexer;
        var cache = new Mock<ICacheClient>();
        cache.Setup(c => c.CacheDatabase()).Returns(() => multiplexer.GetDatabase());
        Lock = new RedisDistributedLock(cache.Object, Options.Create(new DistributedOptions()), NullLogger<RedisDistributedLock>.Instance);
    }

    public ConnectionMultiplexer Multiplexer { get; }

    public IDatabase Database => Multiplexer.GetDatabase();

    public RedisDistributedLock Lock { get; }

    public static async Task<RedisReplica> ConnectAsync(string connectionString)
    {
        var config = ConfigurationOptions.Parse(connectionString, true);
        config.AbortOnConnectFail = false;
        config.ConnectRetry = 3;
        return new RedisReplica(await ConnectionMultiplexer.ConnectAsync(config));
    }

    /// <summary>A replica pointed at a local port nothing listens on.</summary>
    public static Task<RedisReplica> ConnectToClosedPortAsync()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return ConnectAsync($"127.0.0.1:{port},connectTimeout=1000");
    }

    /// <summary>The Redis key Blocks.Distributed stores a lock under (default key prefix).</summary>
    public static string RedisKey(string tenantId, string configId) =>
        "blocks:lock:" + MailBoxSyncPoller.LockKey(tenantId, configId);

    public ValueTask DisposeAsync() => Multiplexer.DisposeAsync();
}

/// <summary>
/// Throwaway Mongo databases on the shared EphemeralMongo, laid out as production: a root database with
/// <c>Tenants</c> and one database per tenant with <c>MailServerConfigurations</c> and <c>MailBoxEntitys</c>.
/// </summary>
internal sealed class MailboxSyncMongo : IDisposable
{
    private readonly string _prefix = "mbs_" + Guid.NewGuid().ToString("N")[..12];
    private readonly ConcurrentDictionary<string, byte> _databases = new();

    public MailboxSyncMongo()
    {
        Client = new MongoClient(MongoIntegrationFixture.ConnectionString);
        Secret = new BlocksSecret { DatabaseConnectionString = MongoIntegrationFixture.ConnectionString, RootDatabaseName = _prefix + "_root" };
        Provider = new Contexts(this);
    }

    public IMongoClient Client { get; }

    public BlocksSecret Secret { get; }

    public IDbContextProvider Provider { get; }

    public IMongoDatabase Root => Database(Secret.RootDatabaseName);

    public IMongoDatabase Tenant(string tenantId) => Database(_prefix + "_t_" + tenantId);

    public IMongoCollection<MailBoxEntity> Mails(string tenantId) => Tenant(tenantId).GetCollection<MailBoxEntity>("MailBoxEntitys");

    public static string NewTenantId() => "t" + Guid.NewGuid().ToString("N")[..10];

    public void AddTenant(string tenantId, params MailServerConfiguration[] configurations)
    {
        Root.GetCollection<Tenant>("Tenants").InsertOne(new Tenant
        {
            ItemId = tenantId,
            TenantId = tenantId,
            IsDisabled = false,
            DbConnectionString = MongoIntegrationFixture.ConnectionString,
            JwtTokenParameters = new JwtTokenParameters { PrivateCertificatePassword = "pass", IssueDate = DateTime.UtcNow },
        });
        if (configurations.Length > 0)
        {
            Tenant(tenantId).GetCollection<MailServerConfiguration>("MailServerConfigurations").InsertMany(configurations);
        }
    }

    public MailBoxSyncRepository Repository() => new(Provider, Secret, new PassThroughBlocksDataAccess());

    public InboundMailIndex Index(Microsoft.Extensions.Logging.ILogger<InboundMailIndex>? logger = null) =>
        new(Provider, logger ?? NullLogger<InboundMailIndex>.Instance);

    public static MailServerConfiguration Inbound(string itemId, MailServiceProvider provider = MailServiceProvider.Zoho) => new()
    {
        ItemId = itemId,
        Provider = provider,
        IsInbound = true,
        SenderUserName = "user",
        AccountPassword = "pass",
        Host = "imap.example.com",
        Port = 993,
    };

    private IMongoDatabase Database(string name)
    {
        _databases.TryAdd(name, 0);
        return Client.GetDatabase(name);
    }

    public void Dispose()
    {
        foreach (var name in _databases.Keys)
        {
            Client.DropDatabase(name);
        }
    }

    private sealed class Contexts(MailboxSyncMongo owner) : IDbContextProvider
    {
        public IMongoDatabase GetDatabase(string tenantId) => owner.Tenant(tenantId);

        public IMongoDatabase GetDatabase() => owner.Root;

        public IMongoDatabase GetDatabase(string connectionString, string databaseName, bool isCacheRefreshed = false) =>
            owner.Database(databaseName);

        public IMongoCollection<T> GetCollection<T>(string collectionName) => owner.Root.GetCollection<T>(collectionName);

        public IMongoCollection<T> GetCollection<T>(string tenantId, string collectionName) =>
            owner.Tenant(tenantId).GetCollection<T>(collectionName);
    }
}

/// <summary>
/// An inbound poller that records, per mailbox, how many polls run at once, how many finished and how many were
/// cancelled. What a poll does is up to the test.
/// </summary>
internal sealed class RecordingInboundPoller(
    Func<MailServerConfiguration, string, CancellationToken, Task> work,
    MailServiceProvider provider = MailServiceProvider.Zoho) : IInboundMailPoller
{
    private readonly ConcurrentDictionary<string, int> _active = new();
    private readonly ConcurrentDictionary<string, int> _maxActive = new();
    private readonly ConcurrentDictionary<string, int> _started = new();
    private readonly ConcurrentDictionary<string, int> _completed = new();
    private readonly ConcurrentDictionary<string, int> _cancelled = new();

    public MailServiceProvider Provider => provider;

    public InboundMailMode Mode => InboundMailMode.Poll;

    public IReadOnlyDictionary<string, int> MaxActive => _maxActive;

    public static string Key(string tenantId, string configId) => tenantId + "/" + configId;

    public int Active(string tenantId, string configId) => _active.GetValueOrDefault(Key(tenantId, configId));

    public int Started(string tenantId, string configId) => _started.GetValueOrDefault(Key(tenantId, configId));

    public int Completed(string tenantId, string configId) => _completed.GetValueOrDefault(Key(tenantId, configId));

    public int Cancelled(string tenantId, string configId) => _cancelled.GetValueOrDefault(Key(tenantId, configId));

    public async Task PollAsync(MailServerConfiguration configuration, string tenantId, CancellationToken cancellationToken = default)
    {
        var key = Key(tenantId, configuration.ItemId);
        _started.AddOrUpdate(key, 1, (_, n) => n + 1);
        var now = _active.AddOrUpdate(key, 1, (_, n) => n + 1);
        _maxActive.AddOrUpdate(key, now, (_, max) => Math.Max(max, now));
        try
        {
            await work(configuration, tenantId, cancellationToken);
            _completed.AddOrUpdate(key, 1, (_, n) => n + 1);
        }
        catch (OperationCanceledException)
        {
            _cancelled.AddOrUpdate(key, 1, (_, n) => n + 1);
            throw;
        }
        finally
        {
            _active.AddOrUpdate(key, 0, (_, n) => n - 1);
        }
    }
}

/// <summary>An IMAP inbox whose messages take <paramref name="perMessage"/> each to fetch.</summary>
internal sealed class SlowImapClientFactory(IReadOnlyList<MimeMessage> messages, TimeSpan perMessage) : IImapClientFactory
{
    public int Fetched;

    public IImapClientWrapper Create() => new Client(this);

    private sealed class Client(SlowImapClientFactory owner) : IImapClientWrapper, IImapFolderWrapper
    {
        public bool IsConnected { get; private set; }
        public bool IsAuthenticated { get; private set; }
        public IImapFolderWrapper Inbox => this;
        public int Count => owner.ReadMessages.Count;

        public Task ConnectAsync(string host, int port, SecureSocketOptions options)
        {
            IsConnected = true;
            return Task.CompletedTask;
        }

        public Task AuthenticateAsync(string userName, string password)
        {
            IsAuthenticated = true;
            return Task.CompletedTask;
        }

        public Task AuthenticateAsync(SaslMechanism mechanism)
        {
            IsAuthenticated = true;
            return Task.CompletedTask;
        }

        public Task OpenAsync(MailKit.FolderAccess access) => Task.CompletedTask;

        public async Task<MimeMessage> GetMessageAsync(int index)
        {
            await Task.Delay(owner.PerMessage);
            Interlocked.Increment(ref owner.Fetched);
            return owner.ReadMessages[index];
        }

        public void Dispose()
        {
        }
    }

    private IReadOnlyList<MimeMessage> ReadMessages => messages;

    private TimeSpan PerMessage => perMessage;
}

internal static class MailBoxSyncTestData
{
    public static MimeMessage Message(string messageId, string body = "body")
    {
        var message = new MimeMessage { MessageId = messageId, Subject = "subject " + messageId };
        message.From.Add(MailboxAddress.Parse("from@example.com"));
        message.To.Add(MailboxAddress.Parse("to@example.com"));
        message.Body = new TextPart("plain") { Text = body };
        message.Date = DateTimeOffset.UtcNow;
        return message;
    }

    /// <summary>Lock timings for the tests: ttl 3 s (rule: at least 3 s), extended every second.</summary>
    public static IConfiguration Config(int lockTtlSeconds = 3, int lockExtendSeconds = 1) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MailBoxSync:PollIntervalSeconds"] = "1",
            ["MailBoxSync:LockTtlSeconds"] = lockTtlSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["MailBoxSync:LockExtendSeconds"] = lockExtendSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
        }).Build();

    public static IConfiguration DefaultConfig() => new ConfigurationBuilder().Build();

    public static async Task<bool> UntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(20);
        }

        return condition();
    }
}
