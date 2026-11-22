using System.Text.Json;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using FluentAssertions;
using Functions.DomainService.Events;
using Functions.DomainService.Queue;
using Functions.DomainService.Utils;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using StackExchange.Redis;
using Workflow.DomainService.Entities;
using Workflow.DomainService.Repositories;
using Workflow.DomainService.Utils;

namespace Workers.Tests.LogicHost;

/// <summary>
/// Plan Task 21: a <see cref="BlocksAction"/> delivered three times (in turn, at the same moment on three replicas, and
/// through RabbitMQ to two replicas: once on each logic action queue plus a redelivery) starts one workflow execution
/// and one function run. Real Mongo (EphemeralMongo), real Redis and RabbitMQ (Testcontainers), the host's own
/// registrations and Genesis's dispatch.
/// <para>
/// The old worker did the same thing the same way (the code is unchanged from the cut-off): one
/// <c>BlocksActionConsumer</c> takes both action queues and runs both sides; each side dedupes on the event id with a
/// short Redis SET NX lock (two deliveries at once) and a stored record found by the event id (every later delivery):
/// <c>ActionStartGuard</c> + <c>WorkflowExecutionRepository.ExistsForActionAsync</c> for workflows,
/// <c>FunctionInvocationService.InvokeFromEventAsync</c> + <c>FunctionRunRepository.FindEventRunAsync</c> for functions.
/// </para>
/// </summary>
[Collection(LogicBrokerCollection.Name)]
public sealed class BlocksActionIdempotenceTests : IAsyncLifetime
{
    private const string ActionName = "iam.user.created";
    private const string WorkflowQueue = "blocks_logic_action_workflow_listener";
    private const string FunctionQueue = "blocks_logic_action_function_listener";

    private readonly LogicBrokerFixture _broker;
    private readonly MongoIntegrationFixture _mongo = new();
    private readonly InMemoryKeyValueStore _keyValues = new();
    private readonly string _tenant = "T" + Guid.NewGuid().ToString("N")[..12];
    private readonly string _workflowId = "wf-" + Guid.NewGuid().ToString("N")[..8];
    private readonly string _functionId = "fn-" + Guid.NewGuid().ToString("N")[..8];
    private readonly string _eventId = "evt_" + Guid.NewGuid().ToString("N");
    private readonly List<LogicReplica> _replicas = [];

    public BlocksActionIdempotenceTests(LogicBrokerFixture broker)
    {
        _broker = broker;
    }

    private static string[] NodeQueues => LogicConstants.AllNodeQueues;

    public async Task InitializeAsync()
    {
        // As Genesis does at startup: the full topology of the worker's configuration, then empty node queues.
        var full = new Logic.Worker.LogicWorkerPart().CreateMessageConfiguration(new BlocksSecret { MessageConnectionString = _broker.RabbitConnection });
        full.Connection = _broker.RabbitConnection;
        await ConfigureRabbitMq.ConfigureQueuesAndExchangesAsync(full);
        await _broker.PurgeAsync([.. NodeQueues, WorkflowQueue, FunctionQueue]);
        await SeedAsync();
    }

    public async Task DisposeAsync()
    {
        foreach (var replica in _replicas)
        {
            await replica.DisposeAsync();
        }

        _mongo.Dispose();
    }

    /// <summary>The action (both switches on), a published workflow listening to it, a deployed function subscribed to it.</summary>
    private async Task SeedAsync()
    {
        _keyValues.Rows[ActionConstants.ActionKey(ActionName)] = new ActionDefinition
        {
            Name = ActionName, Label = "User created", Service = "iam", Workflow = true, Function = true,
        };

        var trigger = new NodeEntity
        {
            Id = "trigger-1",
            Name = "Action",
            Category = LogicConstants.TriggerCategory,
            Type = LogicConstants.ActionTriggerNodeType,
            Version = "v2",
            Position = new Position(),
            Parameters = new BsonDocument { { "eventName", ActionName } },
        };
        WorkflowEntity Workflow() => new()
        {
            ItemId = _workflowId,
            Name = "On user created",
            TenantId = _tenant,
            IsPublished = true,
            PublishedVersionId = "ver-" + _workflowId,
            PublishedMeta = new PublishedWorkflowMeta { TriggerNodes = [trigger] },
            Nodes = [trigger],
        };
        await _mongo.Database.GetCollection<WorkflowEntity>("Workflows").InsertOneAsync(Workflow());
        await _mongo.Database.GetCollection<WorkflowVersionEntity>("WorkflowVersions").InsertOneAsync(new WorkflowVersionEntity
        {
            ItemId = "ver-" + _workflowId,
            WorkflowId = _workflowId,
            TenantId = _tenant,
            Name = "v1",
            Snapshot = Workflow(),
            CreatedDate = DateTime.UtcNow,
        });

        var versionId = "fv-" + _functionId;
        await _mongo.Database.GetCollection<FunctionEntity>(FunctionsConstants.FunctionsCollection).InsertOneAsync(new FunctionEntity
        {
            ItemId = _functionId,
            Name = "on-user-created",
            Status = FunctionStatus.Live,
            ActiveVersionId = versionId,
        });
        await _mongo.Database.GetCollection<FunctionVersionEntity>(FunctionsConstants.FunctionVersionsCollection).InsertOneAsync(new FunctionVersionEntity
        {
            ItemId = versionId,
            FunctionId = _functionId,
            Number = 1,
            ImageDigest = "registry.test/fn@sha256:" + new string('a', 64),
            // Never names the access token: no delegation grant is made for its runs.
            Source = new FunctionSource { IndexJs = "export default async () => ({ ok: true });" },
        });
        await _mongo.Database.GetCollection<FunctionEventSettingsEntity>(FunctionsConstants.FunctionEventSettingsCollection).InsertOneAsync(new FunctionEventSettingsEntity
        {
            ItemId = FunctionEventSettingsEntity.IdFor(_functionId, versionId),
            FunctionId = _functionId,
            VersionId = versionId,
            TriggerEvents = [ActionName],
            ActionsEnabled = true,
        });
    }

    private LogicReplica Replica(RaceGate? workflowCheck = null, RaceGate? functionCheck = null)
    {
        var replica = LogicReplica.Create(_broker, _mongo.DbContextProvider, _keyValues, workflowCheck, functionCheck);
        _replicas.Add(replica);
        return replica;
    }

    private BlocksContext MessageContext() => TestBlocksContext.Create(_tenant, "user-1", "org-1")!;

    private string OldJson() => JsonSerializer.Serialize(new BlocksAction
    {
        Id = _eventId,
        Action = ActionName,
        Time = new DateTime(2026, 11, 16, 9, 20, 0, DateTimeKind.Utc),
        OrganizationId = "org-1",
        DataJson = """{"userId":"u-9"}""",
    });

    /// <summary>One delivery as a Genesis message worker makes it: the message's context, then the dispatch.</summary>
    private async Task DeliverAsync(LogicReplica replica, string json)
    {
        BlocksContext.SetContext(MessageContext());
        try
        {
            await replica.Dispatcher.ProcessMessageAsync(nameof(BlocksAction), json);
        }
        finally
        {
            BlocksContext.ClearContext();
        }
    }

    private Task<long> WorkflowStartsAsync() =>
        _mongo.Database.GetCollection<WorkflowExecutionEntity>("WorkflowExecutions")
            .CountDocumentsAsync(WorkflowExecutionRepository.ActionExecutionFilter(_workflowId, _eventId));

    private async Task<List<FunctionRunEntity>> FunctionRunsAsync() =>
        await _mongo.Database.GetCollection<FunctionRunEntity>(FunctionsConstants.FunctionRunsCollection)
            .Find(r => r.FunctionId == _functionId && r.InvokedById == _eventId).ToListAsync();

    private async Task<uint> NodeMessagesAsync()
    {
        uint total = 0;
        foreach (var queue in NodeQueues)
        {
            total += await _broker.MessageCountAsync(queue);
        }

        return total;
    }

    /// <summary>Run jobs queued for the runners (both run streams) that belong to this test's runs.</summary>
    private async Task<int> QueuedRunJobsAsync(IEnumerable<string> runIds)
    {
        var ids = runIds.ToHashSet(StringComparer.Ordinal);
        var multiplexer = await ConnectionMultiplexer.ConnectAsync(_broker.RedisConnection);
        await using var _ = multiplexer;
        var database = multiplexer.GetDatabase();
        var jobs = 0;
        foreach (var stream in new[] { FunctionQueueKeys.RunsStream, FunctionQueueKeys.EventRunsStream })
        {
            foreach (var entry in await database.StreamRangeAsync(stream))
            {
                if (entry.Values.Any(v => v.Name == "runId" && ids.Contains((string)v.Value!)))
                {
                    jobs++;
                }
            }
        }

        return jobs;
    }

    private async Task AssertOneStartEachAsync(params LogicReplica[] replicas)
    {
        var because = "replica logs: " + string.Join(Environment.NewLine, replicas.Select(r => r.Errors.ToString()));

        (await WorkflowStartsAsync()).Should().Be(1, "one workflow execution per event and workflow; " + because);
        (await NodeMessagesAsync()).Should().Be(1u, "one node message: the one execution's trigger step; " + because);

        var runs = await FunctionRunsAsync();
        runs.Should().ContainSingle("one function run per event and function; " + because)
            .Which.InvokedBy.Should().Be(InvokedByType.Event);
        (await QueuedRunJobsAsync(runs.Select(r => r.ItemId))).Should().Be(1, "one run job queued for the runners; " + because);
    }

    [Fact(Skip = "Task 5: routers")]
    public async Task Delivered_three_times_in_turn_it_starts_one_workflow_and_one_function()
    {
        var replica = Replica();

        for (var i = 0; i < 3; i++)
        {
            await DeliverAsync(replica, OldJson());
        }

        await AssertOneStartEachAsync(replica);
    }

    [Fact(Skip = "Task 5: routers")]
    public async Task Delivered_three_times_at_once_on_three_replicas_it_starts_one_workflow_and_one_function()
    {
        // Each side's "already started?" read holds a delivery until all three are there (or 3 s have passed), so the
        // three are certain to race for it: only the Redis start lock can keep two of them from starting too.
        var workflowCheck = new RaceGate(3, TimeSpan.FromSeconds(3));
        var functionCheck = new RaceGate(3, TimeSpan.FromSeconds(3));
        LogicReplica[] replicas =
        [
            Replica(workflowCheck, functionCheck), Replica(workflowCheck, functionCheck), Replica(workflowCheck, functionCheck),
        ];
        var json = OldJson();
        using var start = new Barrier(replicas.Length);

        // Each on its own thread, released together, as three pods taking the same event at the same moment.
        await Task.WhenAll(replicas.Select(replica => Task.Run(async () =>
        {
            start.SignalAndWait(TimeSpan.FromSeconds(30));
            await DeliverAsync(replica, json);
        })));

        await AssertOneStartEachAsync(replicas);
        // The lock turned deliveries away before the read (one that comes after the first start sees its record instead).
        workflowCheck.Arrived.Should().BeLessThan(3);
        functionCheck.Arrived.Should().BeLessThan(3);
    }

    [Fact(Skip = "Task 5: routers")]
    public async Task Sent_through_RabbitMQ_to_both_action_queues_and_redelivered_it_starts_one_workflow_and_one_function()
    {
        LogicReplica[] replicas = [Replica(), Replica()];
        foreach (var replica in replicas)
        {
            await replica.StartConsumingAsync(_broker,
                ConsumerSubscription.BindToQueue(WorkflowQueue, 10), ConsumerSubscription.BindToQueue(FunctionQueue, 10));
        }

        // An old Api pod's Genesis client: the action goes to each queue whose switch is on, and once more (a redelivery).
        var sending = new MessageConfiguration
        {
            Connection = _broker.RabbitConnection,
            RabbitMqConfiguration = new RabbitMqConfiguration(),
        };
        var client = new RabbitMessageClient(
            NullLogger<RabbitMessageClient>.Instance,
            new RabbitMqService(NullLogger<RabbitMqService>.Instance, sending),
            sending,
            new System.Diagnostics.ActivitySource("Workers.Tests.OldPod"),
            Mock.Of<IDelegationGrantFactory>());
        var action = JsonSerializer.Deserialize<BlocksAction>(OldJson())!;
        BlocksContext.SetContext(MessageContext());
        try
        {
            foreach (var queue in new[] { WorkflowQueue, FunctionQueue, WorkflowQueue })
            {
                await client.SendToConsumerAsync(new ConsumerMessage<BlocksAction> { ConsumerName = queue, Payload = action });
            }
        }
        finally
        {
            BlocksContext.ClearContext();
        }

        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (replicas.Sum(r => r.Handled) < 3 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
        }

        replicas.Sum(r => r.Handled).Should().Be(3, "Genesis's worker takes all three messages off the queues");
        replicas.Sum(r => r.WorkerLog.Entries.Count(e => e.Message.StartsWith("Message processed successfully", StringComparison.Ordinal)))
            .Should().Be(3, "every delivery is handled without error and acked");
        await AssertOneStartEachAsync(replicas);
    }
}
