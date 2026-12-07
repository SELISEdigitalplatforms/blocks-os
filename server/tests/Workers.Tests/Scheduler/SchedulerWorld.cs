using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Blocks.Distributed;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using Hangfire;
using Hangfire.Common;
using Hangfire.Mongo;
using Hangfire.Server;
using Hangfire.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using Moq;
using Scheduler.DomainService.Models;
using Scheduler.DomainService.Repositories;
using Scheduler.DomainService.Services;
using Scheduler.DomainService.Utils;
using StackExchange.Redis;
using Testcontainers.Redis;

namespace Workers.Tests.SchedulerHost;

/// <summary>One Redis container for the scheduler tests (they run one at a time: timing matters).</summary>
public sealed class SchedulerRedisFixture : IAsyncLifetime
{
    public RedisContainer Container { get; } = new RedisBuilder("redis:7.4-alpine").Build();

    public string ConnectionString => Container.GetConnectionString();

    public Task InitializeAsync() => Container.StartAsync();

    public Task DisposeAsync() => Container.DisposeAsync().AsTask();
}

[CollectionDefinition(Name)]
public sealed class SchedulerCollection : ICollectionFixture<SchedulerRedisFixture>
{
    public const string Name = "Scheduler worker redis";
}

/// <summary>
/// One test's state on the real test Mongo (EphemeralMongo): a throwaway database holding the tenant registry and the
/// tenant's <c>Schedules</c>, and a Hangfire database of its own (the production name is fixed; tests run side by side).
/// The tenant id and the schedule ids contain dashes, as real ones do, so a recurring job id cannot be split back.
/// </summary>
internal sealed class SchedulerWorld : IDisposable
{
    public SchedulerWorld()
    {
        Mongo.Collection<Tenant>("Tenants").InsertOne(NewTenant());
    }

    public MongoIntegrationFixture Mongo { get; } = new();

    public string TenantId { get; } = "tenant-" + Guid.NewGuid().ToString("N")[..8];

    public string HangfireDatabase { get; } = "hf_" + Guid.NewGuid().ToString("N");

    /// <summary>Every message a replica's publisher sent, in order.</summary>
    public ConcurrentQueue<ConsumerMessage<PublishScheduleCommand>> Sent { get; } = new();

    public IBlocksSecret Secret => new BlocksSecret
    {
        DatabaseConnectionString = MongoIntegrationFixture.ConnectionString,
        RootDatabaseName = Mongo.DatabaseName,
    };

    public IScheduleRepository NewRepository() => new ScheduleRepository(
        NullLogger<ScheduleRepository>.Instance, Mongo.DbContextProvider, Secret, new PassThroughBlocksDataAccess(), TestTenantDbKeys.NoKey());

    public IMessageClient NewMessageClient()
    {
        var client = new Mock<IMessageClient>();
        client.Setup(c => c.SendToConsumerAsync(It.IsAny<ConsumerMessage<PublishScheduleCommand>>()))
            .Callback<ConsumerMessage<PublishScheduleCommand>>(Sent.Enqueue)
            .Returns(Task.CompletedTask);
        return client.Object;
    }

    public ITenants NewTenants()
    {
        var tenants = new Mock<ITenants>();
        tenants.Setup(t => t.GetTenantByID(TenantId)).Returns(NewTenant);
        return tenants.Object;
    }

    /// <summary>Adds another tenant to the root registry (same test database); returns its id.</summary>
    public string AddTenant(bool disabled)
    {
        var tenant = NewTenant();
        tenant.TenantId = "tenant-" + Guid.NewGuid().ToString("N")[..8];
        tenant.ItemId = Guid.NewGuid().ToString("N"); // the document id
        tenant.IsDisabled = disabled;
        Mongo.Collection<Tenant>("Tenants").InsertOne(tenant);
        return tenant.TenantId;
    }

    /// <summary>
    /// Rewrites the registry so this world's tenant id has a disabled record stored ahead of the enabled one (two
    /// documents, one tenant id), as seen in prod: a first-match read returns the disabled copy.
    /// </summary>
    public void PutDisabledDuplicateFirst()
    {
        var tenants = Mongo.Collection<Tenant>("Tenants");
        tenants.DeleteMany(Builders<Tenant>.Filter.Eq(t => t.TenantId, TenantId));

        var stale = NewTenant();
        stale.ItemId = Guid.NewGuid().ToString("N");
        stale.IsDisabled = true;
        tenants.InsertOne(stale);

        var live = NewTenant();
        live.ItemId = Guid.NewGuid().ToString("N");
        tenants.InsertOne(live);
    }

    private Tenant NewTenant() => new()
    {
        TenantId = TenantId,
        DbConnectionString = MongoIntegrationFixture.ConnectionString,
        DBName = Mongo.DatabaseName,
        JwtTokenParameters = new JwtTokenParameters { IssueDate = DateTime.UtcNow, PrivateCertificatePassword = "x" },
    };

    public static string NewScheduleId() => Guid.NewGuid().ToString();

    /// <summary>A workflow schedule as <c>ScheduleService.CreateWorkflowScheduleAsync</c> stores it.</summary>
    public static Schedule Workflow(string id, string cron = "0 9 * * *", bool active = true, string? timeZone = null) => new()
    {
        ItemId = id,
        Name = "wf-" + id,
        Payload = "{\"workflowId\":\"wf-1\",\"triggerId\":\"node-1\"}",
        CronExpression = cron,
        TimeZone = timeZone,
        IsActive = active,
        Kind = ScheduleKind.Internal,
        TriggerType = ScheduleTriggerType.Queue,
        Queue = new QueueConfiguration { QueueName = SchedulerConstants.WorkflowSchedulerTriggerQueue },
        CreatedBy = "user-1",
        CreatedDate = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
    };

    public Schedule Save(Schedule schedule)
    {
        Mongo.Collection<Schedule>("Schedules").ReplaceOne(
            Builders<Schedule>.Filter.Eq(s => s.ItemId, schedule.ItemId), schedule, new ReplaceOptions { IsUpsert = true });
        return schedule;
    }

    public void Delete(string scheduleId) =>
        Mongo.Collection<Schedule>("Schedules").DeleteOne(Builders<Schedule>.Filter.Eq(s => s.ItemId, scheduleId));

    public string JobId(string scheduleId) => $"{scheduleId}-{TenantId}";

    /// <summary>A Hangfire storage on this world's Hangfire database, configured as the worker configures it.</summary>
    public MongoStorage NewStorage() => SchedulerHangfireStorage.Create(MongoIntegrationFixture.ConnectionString, HangfireDatabase);

    /// <summary>The recurring jobs in <paramref name="storage"/>, by id.</summary>
    public static IReadOnlyDictionary<string, RecurringJobDto> Jobs(JobStorage storage)
    {
        using var connection = storage.GetConnection();
        return connection.GetRecurringJobs().ToDictionary(j => j.Id);
    }

    /// <summary>A job registered the way the old code did, straight through Hangfire (a stale job, for reseed tests).</summary>
    public void SeedJob(JobStorage storage, string scheduleId, string cron = "0 1 * * *", string? tenantId = null)
    {
        tenantId ??= TenantId;
        new RecurringJobManager(storage).AddOrUpdate<SchedulePublisherService>(
            $"{scheduleId}-{tenantId}", p => p.Publish(scheduleId, tenantId), cron, new RecurringJobOptions());
    }

    public void Dispose()
    {
        Mongo.Client.DropDatabase(HangfireDatabase);
        Mongo.Dispose();
    }
}

/// <summary>What a test changes in a replica.</summary>
internal sealed class ReplicaSetup
{
    public ScheduleApplyOptions Apply { get; set; } = SchedulerReplica.FastOptions();

    public IScheduleRepository? Repository { get; set; }

    /// <summary>The registry's time-zone data probe; null for the real one.</summary>
    public Func<bool>? ZoneDataAvailable { get; set; }

    /// <summary>Wraps the job manager the registry writes through.</summary>
    public Func<IRecurringJobManager, IRecurringJobManager>? WrapJobs { get; set; }

    public RecordingLogger<ScheduleJobRegistry> Log { get; } = new();

    /// <summary>The publisher's history recorder; null for none.</summary>
    public IScheduleExecutionRecorder? Recorder { get; set; }
}

/// <summary>A fire seen by a Hangfire server: which recurring job, and the occurrence it was created for.</summary>
internal sealed record Fire(string Server, string RecurringJobId, long Occurrence, DateTime PerformedUtc);

/// <summary>
/// One Scheduler.Worker "replica": its own Redis connection (configured like Genesis <c>RedisClient</c>) with the real
/// <see cref="RedisDistributedLock"/>, its own <see cref="MongoStorage"/> on the shared Hangfire database, the real
/// <see cref="ScheduleJobRegistry"/> and publisher, and optionally a Hangfire server.
/// </summary>
internal sealed class SchedulerReplica : IAsyncDisposable
{
    private BackgroundJobServer? _server;

    private SchedulerReplica(string name, SchedulerWorld world, ConnectionMultiplexer multiplexer, ReplicaSetup setup)
    {
        Name = name;
        World = world;
        Multiplexer = multiplexer;
        var cache = new Mock<ICacheClient>();
        cache.Setup(c => c.CacheDatabase()).Returns(() => multiplexer.GetDatabase());
        Lock = new RedisDistributedLock(cache.Object, Options.Create(new DistributedOptions()), NullLogger<RedisDistributedLock>.Instance);
        Storage = world.NewStorage();
        Jobs = new RecurringJobManager(Storage);
        Repository = setup.Repository ?? world.NewRepository();
        Registry = new ScheduleJobRegistry(
            Repository, setup.WrapJobs?.Invoke(Jobs) ?? Jobs, Storage, Lock, setup.Log, Options.Create(setup.Apply), zoneDataAvailable: setup.ZoneDataAvailable);
        Publisher = new SchedulePublisherService(
            NullLogger<SchedulePublisherService>.Instance, world.NewRepository(), world.NewMessageClient(), world.NewTenants(), setup.Recorder);
    }

    public string Name { get; }
    public SchedulerWorld World { get; }
    public ConnectionMultiplexer Multiplexer { get; }
    public RedisDistributedLock Lock { get; }
    public MongoStorage Storage { get; }
    public RecurringJobManager Jobs { get; }
    public IScheduleRepository Repository { get; }
    public ScheduleJobRegistry Registry { get; }
    public SchedulePublisherService Publisher { get; }

    public static ScheduleApplyOptions FastOptions() => new() { LockTtl = TimeSpan.FromSeconds(3), LockWait = TimeSpan.FromSeconds(20) };

    public static async Task<SchedulerReplica> ConnectAsync(
        string name, SchedulerWorld world, string redisConnection, ScheduleApplyOptions? options = null, IScheduleRepository? repository = null,
        ReplicaSetup? setup = null)
    {
        setup ??= new ReplicaSetup();
        setup.Apply = options ?? setup.Apply;
        setup.Repository = repository ?? setup.Repository;
        var config = ConfigurationOptions.Parse(redisConnection, true);
        config.AbortOnConnectFail = false;
        config.ConnectRetry = 3;
        var multiplexer = await ConnectionMultiplexer.ConnectAsync(config);
        return new SchedulerReplica(name, world, multiplexer, setup);
    }

    /// <summary>A replica whose Redis is a local port nothing listens on.</summary>
    public static Task<SchedulerReplica> ConnectToClosedPortAsync(string name, SchedulerWorld world, ScheduleApplyOptions? options = null)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return ConnectAsync(name, world, $"127.0.0.1:{port},connectTimeout=1000", options);
    }

    /// <summary>Starts a Hangfire server on this replica's storage. Every successful perform is added to <paramref name="fires"/>.</summary>
    public void StartServer(
        ConcurrentQueue<Fire> fires, TimeSpan schedulePollingInterval, Microsoft.Extensions.Logging.ILogger<OccurrenceGuardFilter>? guardLogger = null,
        TimeSpan? maxStartDelay = null)
    {
        // The production guard (one send per occurrence), on this world's Hangfire database.
        var guard = new OccurrenceGuardFilter(
            new OccurrenceClaims(World.Mongo.Client.GetDatabase(World.HangfireDatabase)), TimeProvider.System,
            guardLogger ?? NullLogger<OccurrenceGuardFilter>.Instance, maxStartDelay);
        var filters = new JobFilterCollection { new FireRecorder(Name, fires), guard };
        var options = new BackgroundJobServerOptions();
        SchedulerHangfireStorage.ConfigureServer(options, new SchedulerOptions().WorkerCount); // production settings, then test timing
        options.ServerName = Name + "-" + Guid.NewGuid().ToString("N")[..6];
        options.SchedulePollingInterval = schedulePollingInterval;
        options.Activator = new PublisherActivator(Publisher);
        options.FilterProvider = new JobFilterProviderCollection(JobFilterProviders.Providers, filters);
        options.StopTimeout = TimeSpan.FromSeconds(5);
        options.ShutdownTimeout = TimeSpan.FromSeconds(10);
        _server = new BackgroundJobServer(options, Storage);
    }

    public void StopServer()
    {
        _server?.SendStop();
        _server?.Dispose();
        _server = null;
    }

    public async ValueTask DisposeAsync()
    {
        StopServer();
        Publisher.Dispose();
        await Multiplexer.DisposeAsync();
    }

    private sealed class PublisherActivator(SchedulePublisherService publisher) : JobActivator
    {
        public override object ActivateJob(Type jobType) =>
            jobType == typeof(SchedulePublisherService) ? publisher : base.ActivateJob(jobType);
    }

    private sealed class FireRecorder(string server, ConcurrentQueue<Fire> fires) : IServerFilter
    {
        public void OnPerforming(PerformingContext context)
        {
        }

        public void OnPerformed(PerformedContext context)
        {
            if (context.Exception is null && !context.Canceled)
            {
                fires.Enqueue(new Fire(
                    server,
                    context.GetJobParameter<string>("RecurringJobId"),
                    context.GetJobParameter<long>("Time"),
                    DateTime.UtcNow));
            }
        }
    }
}

/// <summary>
/// The real repository, with a gate after <see cref="GetByIdAsync"/>: while armed, the next read signals
/// <see cref="ReadDone"/> and waits for <see cref="Release"/> (the apply still holds its lock).
/// </summary>
internal sealed class GatedRepository(IScheduleRepository inner) : IScheduleRepository
{
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _armed;

    public TaskCompletionSource ReadDone { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Gates the next read only (one use per instance).</summary>
    public void Arm() => Volatile.Write(ref _armed, 1);

    public void Release() => _release.TrySetResult();

    public async Task<Schedule?> GetByIdAsync(string scheduleId, string tenantId = "")
    {
        var schedule = await inner.GetByIdAsync(scheduleId, tenantId);
        if (Interlocked.Exchange(ref _armed, 0) == 1)
        {
            ReadDone.TrySetResult();
            await _release.Task;
        }

        return schedule;
    }

    public Task<bool> IsTenantActiveAsync(string tenantId) => inner.IsTenantActiveAsync(tenantId);
    public Task CreateAsync(Schedule schedule) => inner.CreateAsync(schedule);
    public Task UpdateAsync(Schedule schedule) => inner.UpdateAsync(schedule);
    public Task<bool> DeleteAsync(string itemId, string tenantId = "") => inner.DeleteAsync(itemId, tenantId);
    public Task<List<Scheduler.DomainService.Dtos.SchedularDto>> GetSchedulesFromAllTenantsAsync() => inner.GetSchedulesFromAllTenantsAsync();

    public Task<(List<Schedule>? Items, long TotalCount)> GetAllAsync(string searchKey, int pageNumber, int pageSize, ScheduleKind? scheduleKind = null) =>
        inner.GetAllAsync(searchKey, pageNumber, pageSize, scheduleKind);

    public Task<Scheduler.DomainService.Repositories.ScheduleExportRead> GetApplicationForExportAsync(IReadOnlyCollection<string>? itemIds, int limit) =>
        inner.GetApplicationForExportAsync(itemIds, limit);

    public Task<IReadOnlySet<string>> GetApplicationNamesAsync(IReadOnlyCollection<string> names) => inner.GetApplicationNamesAsync(names);
}

internal static class Poll
{
    public static async Task<bool> UntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(50);
        }

        return condition();
    }
}
