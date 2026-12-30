using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blocks.DataTransfer;
using Blocks.DataTransfer.Areas;
using Blocks.DataTransfer.Contracts;
using Blocks.DataTransfer.Jobs;
using Blocks.DataTransfer.Migration;
using Blocks.Genesis;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using static Shared.Tests.DataTransfer.Jobs.JobTestSupport;

namespace Shared.Tests.DataTransfer.Migration;

/// <summary>
/// Environment migration over a name-key area: the area's own export in the source, its review and import in the
/// target, rows chosen by the switches, secrets copied only when asked, and the step jobs run one after another.
/// </summary>
public sealed class TransferMigrationTests : IDisposable
{
    private const string Source = "source-1";
    private const string Target = "target-1";

    private sealed class NameArea : TransferArea
    {
        public override string Area => "names";

        public override string Format => "blocks.names";

        public override int FormatVersion => 1;

        public override TransferKeyKind KeyKind => TransferKeyKind.Name;

        public override string JobQueue => "names_queue";

        public override IReadOnlyCollection<string> SecretFields => ["secret"];
    }

    /// <summary>Each tenant's items, as the environment's database would hold them.</summary>
    private sealed class World
    {
        public ConcurrentDictionary<string, List<TransferExisting>> Items { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, string> Secrets { get; } = new(StringComparer.Ordinal);

        public List<TransferExisting> Of(string tenant) => Items.GetOrAdd(tenant, _ => []);
    }

    /// <summary>Items <c>{ name, value, secret? }</c> of the current context's tenant.</summary>
    private sealed class Names(World world) : TransferItems
    {
        private List<TransferExisting> Here => world.Of(BlocksContext.GetContext()!.TenantId);

        public override string Area => "names";

        public override Task<IReadOnlyList<JsonObject>> ExportAsync(IReadOnlyCollection<string>? ids, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<JsonObject>>([.. Here.Select(h => (JsonObject)h.Item.DeepClone())]);

        public override string? KeyOf(JsonObject item) => item["name"]?.GetValue<string>();

        public override Task<IReadOnlyList<TransferExisting>> FindAsync(IReadOnlyCollection<string> keys, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<TransferExisting>>([.. Here.Where(h => keys.Contains(h.Key, KeyComparer))]);

        public override Task<string> CreateAsync(JsonObject item, CancellationToken ct)
        {
            var id = "new-" + KeyOf(item);
            Here.Add(new TransferExisting(id, KeyOf(item)!, item));
            return Task.FromResult(id);
        }

        public override Task UpdateAsync(TransferExisting existing, JsonObject item, CancellationToken ct)
        {
            Here.Remove(existing);
            Here.Add(new TransferExisting(existing.Id, existing.Key, item));
            return Task.CompletedTask;
        }
    }

    /// <summary>Secrets of the source by item name; a new item needs one.</summary>
    private sealed class NameSecrets(World world) : ITransferSecretReader
    {
        public string Area => "names";

        public Task<IReadOnlyList<IReadOnlyDictionary<string, string>>> ReadAsync(IReadOnlyList<JsonObject> items, CancellationToken ct)
        {
            BlocksContext.GetContext()!.TenantId.Should().Be(Source, "secrets are read in the source");
            return Task.FromResult<IReadOnlyList<IReadOnlyDictionary<string, string>>>([.. items.Select(i =>
                world.Secrets.TryGetValue(i["name"]!.GetValue<string>(), out var secret)
                    ? new Dictionary<string, string>(StringComparer.Ordinal) { ["secret"] = secret }
                    : (IReadOnlyDictionary<string, string>)new Dictionary<string, string>(StringComparer.Ordinal))]);
        }

        public bool NeedsSecretToCreate(JsonObject item) => true;
    }

    private readonly World _world = new();
    private readonly ServiceProvider _provider;

    public TransferMigrationTests()
    {
        SetContext(tenantId: "console-1");
        var tenants = new Mock<ITenants>();
        foreach (var key in new[] { Source, Target, "console-1" })
        {
            var tenant = DataTransferTestSupport.Tenant(key, key, "dev");
            tenant.TenantSalt = "salt-" + key;
            tenants.Setup(t => t.GetTenantByID(key)).Returns(tenant);
        }

        var services = new ServiceCollection();
        services.AddSingleton(_world);
        services.AddSingleton<TimeProvider>(Time());
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddScoped<IDataTransferHelper>(_ => DataTransferTestSupport.Helper(tenants: tenants.Object));
        services.AddSingleton<TransferHandlerRegistry>();
        services.AddNameKeyTransfer<NameArea, Names>();
        services.AddTransferSecretReader<NameSecrets>();
        services.AddTransferMigration();
        services.AddSingleton(Mock.Of<IDbContextProvider>());
        _provider = services.BuildServiceProvider();

        _world.Of(Source).AddRange([Existing("a", "1"), Existing("b", "2"), Existing("c", "3")]);
        _world.Of(Target).AddRange([Existing("a", "1"), Existing("b", "1"), Existing("d", "9")]);
    }

    public void Dispose()
    {
        _provider.Dispose();
        BlocksContext.ClearContext();
    }

    private static TransferExisting Existing(string name, string value) =>
        new("id-" + name, name, new JsonObject { ["name"] = name, ["value"] = value });

    private AreaMigrationStep Step() =>
        new(new NameArea(), _provider.GetRequiredService<ITransferMigrationPlaces>());

    private static TransferMigrationRun Run(bool update = false, bool copySecrets = false) =>
        new(Source, Target, update, copySecrets, "job-1");

    private string? ValueIn(string tenant, string name) =>
        _world.Of(tenant).SingleOrDefault(i => i.Key == name)?.Item["value"]?.GetValue<string>();

    [Fact]
    public async Task Review_counts_new_changed_and_same_without_writing()
    {
        _world.Secrets["c"] = "s-c";

        var review = await Step().ReviewAsync(Run(copySecrets: true), CancellationToken.None);

        review.New.Should().Be(1);
        review.Update.Should().Be(0, "changed items are left when the update switch is off");
        review.Unchanged.Should().Be(2);
        review.Blocked.Should().Be(0);
        _world.Of(Target).Should().HaveCount(3, "a review writes nothing");
    }

    [Fact]
    public async Task Review_counts_changed_items_as_updates_when_the_switch_is_on()
    {
        _world.Secrets["c"] = "s-c";

        var review = await Step().ReviewAsync(Run(update: true, copySecrets: true), CancellationToken.None);

        review.New.Should().Be(1);
        review.Update.Should().Be(1);
        review.Unchanged.Should().Be(1);
    }

    [Fact]
    public async Task Apply_creates_new_updates_changed_and_deletes_nothing()
    {
        _world.Secrets["c"] = "s-c";

        var result = await Step().ApplyAsync(Run(update: true, copySecrets: true), CancellationToken.None);

        result.Created.Should().Be(1);
        result.Updated.Should().Be(1);
        ValueIn(Target, "b").Should().Be("2");
        ValueIn(Target, "c").Should().Be("3");
        ValueIn(Target, "d").Should().Be("9", "an item only in the target stays");
        _world.Of(Source).Should().HaveCount(3, "the source is only read");
    }

    [Fact]
    public async Task Apply_leaves_changed_items_when_the_switch_is_off()
    {
        _world.Secrets["c"] = "s-c";

        await Step().ApplyAsync(Run(copySecrets: true), CancellationToken.None);

        ValueIn(Target, "b").Should().Be("1");
    }

    [Fact]
    public async Task Copied_secret_is_written_with_the_new_item()
    {
        _world.Secrets["c"] = "s-c";

        await Step().ApplyAsync(Run(copySecrets: true), CancellationToken.None);

        _world.Of(Target).Single(i => i.Key == "c").Item["secret"]!.GetValue<string>().Should().Be("s-c");
    }

    [Fact]
    public async Task Without_copied_secrets_a_new_item_that_needs_one_is_reported_and_not_created()
    {
        _world.Secrets["c"] = "s-c";

        var review = await Step().ReviewAsync(Run(), CancellationToken.None);
        var result = await Step().ApplyAsync(Run(), CancellationToken.None);

        review.New.Should().Be(0);
        review.Blocked.Should().Be(1);
        review.Issues.Should().ContainSingle(i => i.Name == "c" && i.Code == DataTransferCodes.SecretRequired);
        result.Created.Should().Be(0);
        result.Rows.Should().ContainSingle(r => r.Name == "c" && r.ReasonCode == DataTransferCodes.SecretRequired);
        _world.Of(Target).Should().NotContain(i => i.Key == "c");
    }

    [Fact]
    public async Task An_empty_source_moves_nothing()
    {
        _world.Of(Source).Clear();

        var review = await Step().ReviewAsync(Run(), CancellationToken.None);
        var result = await Step().ApplyAsync(Run(), CancellationToken.None);

        review.New.Should().Be(0);
        review.Issues.Should().BeEmpty();
        result.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task Service_reviews_each_chosen_area_and_reports_one_it_cannot_serve()
    {
        _world.Secrets["c"] = "s-c";
        var service = _provider.CreateScope().ServiceProvider.GetRequiredService<ITransferMigrationService>();

        var reviews = await service.ReviewAsync(Source, Target,
            [new TransferMigrationChoice { Area = "nope" }, new TransferMigrationChoice { Area = "names", CopySecrets = true }], CancellationToken.None);

        reviews.Select(r => r.Area).Should().Equal(["nope", "names"], "areas outside the dependency order keep the order given");
        reviews[0].ReasonCode.Should().Be(DataTransferCodes.HandlerMissing);
        reviews[1].New.Should().Be(1);
        BlocksContext.GetContext()!.TenantId.Should().Be("console-1", "the caller's context is unchanged");
    }

    [Fact]
    public void Order_puts_references_first_and_unknown_areas_last()
    {
        TransferMigrationOrder.Of("localization").Should().BeLessThan(TransferMigrationOrder.Of("localization-keys"));
        TransferMigrationOrder.Of("iam").Should().BeLessThan(TransferMigrationOrder.Of("notification-config"));
        TransferMigrationOrder.Of("mail-template").Should().BeLessThan(TransferMigrationOrder.Of("mfa"));
        TransferMigrationOrder.Of("unknown").Should().Be(TransferMigrationOrder.Areas.Count);
    }

    private sealed class FakeMigrationStore : ITransferMigrationStore
    {
        public TransferMigrationRecord Record { get; } = new() { Id = "m-1", Steps = [new(), new()] };

        public Task InsertAsync(string recordTenantId, TransferMigrationRecord record, CancellationToken ct) => Task.CompletedTask;

        public Task<TransferMigrationRecord?> GetAsync(string recordTenantId, string migrationId, CancellationToken ct) =>
            Task.FromResult<TransferMigrationRecord?>(Record);

        public Task SaveStepAsync(string recordTenantId, string migrationId, int index, TransferMigrationStepRecord step, string status, CancellationToken ct)
        {
            Record.Steps[index] = step;
            Record.Status = status;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<TransferMigrationRecord>> ListAsync(string recordTenantId, string tenantGroupId, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<TransferMigrationRecord>>([Record]);
    }

    private static TransferMigrationPlan Plan(int index) => new()
    {
        MigrationId = "m-1",
        RecordTenantId = "console-1",
        SourceTenantId = Source,
        TargetTenantId = Target,
        Steps =
        [
            new TransferMigrationStepPlan { Area = "names", Queue = "names_queue", UpdateExisting = true, CopySecrets = true },
            new TransferMigrationStepPlan { Area = "other", Queue = "other_queue" },
        ],
        Index = index,
    };

    private (TransferMigrationJobRunner Runner, FakeMigrationStore Store, Mock<IDataTransferJobService> Jobs) JobRunner(IServiceProvider scope, bool fullAccess = true)
    {
        var access = new Mock<IMemberAccess>();
        access.Setup(a => a.GetAsync(It.IsAny<string>(), It.IsAny<string>(), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MemberAccess(isMember: true, isOwner: fullAccess, null));
        var store = new FakeMigrationStore();
        var jobs = new Mock<IDataTransferJobService>();
        var runner = new TransferMigrationJobRunner(scope.GetRequiredService<TransferMigrationSteps>(), store, jobs.Object, access.Object, Time(),
            NullLogger<TransferMigrationJobRunner>.Instance);
        return (runner, store, jobs);
    }

    private static DataTransferJob Job(int index) => new()
    {
        JobId = "job-" + index,
        Kind = TransferKinds.Migrate,
        Area = Plan(index).Steps[index].Area,
        ParametersJson = JsonSerializer.Serialize(Plan(index), DataTransferJson.Options),
    };

    [Fact]
    public async Task A_step_job_applies_records_its_result_and_queues_the_next_step()
    {
        _world.Secrets["c"] = "s-c";
        using var scope = _provider.CreateScope();
        var (runner, store, jobs) = JobRunner(scope.ServiceProvider);
        var job = Job(0);

        await runner.RunAsync(job, CancellationToken.None);

        job.Status.Should().Be(TransferStatuses.Done);
        store.Record.Steps[0].Status.Should().Be(TransferMigrationStatuses.Done);
        store.Record.Steps[0].Created.Should().Be(1);
        store.Record.Steps[0].Updated.Should().Be(1);
        store.Record.Status.Should().Be(TransferMigrationStatuses.Running);
        jobs.Verify(j => j.StartMigrationStepAsync(It.Is<TransferMigrationPlan>(p => p.Index == 1 && p.MigrationId == "m-1"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_step_of_a_user_without_full_access_writes_nothing()
    {
        using var scope = _provider.CreateScope();
        var (runner, store, _) = JobRunner(scope.ServiceProvider, fullAccess: false);
        var job = Job(0);

        await runner.RunAsync(job, CancellationToken.None);

        job.Status.Should().Be(TransferStatuses.Failed);
        store.Record.Steps[0].ReasonCode.Should().Be(DataTransferCodes.MigrationNeedsFullAccess);
        store.Record.Steps[0].Created.Should().Be(0);
    }

    [Fact]
    public async Task A_failing_last_step_is_recorded_and_ends_the_migration_as_failed()
    {
        using var scope = _provider.CreateScope();
        var (runner, store, jobs) = JobRunner(scope.ServiceProvider);
        var job = Job(1);

        await runner.RunAsync(job, CancellationToken.None);

        job.Status.Should().Be(TransferStatuses.Failed);
        store.Record.Steps[1].ReasonCode.Should().Be(DataTransferCodes.HandlerMissing);
        store.Record.Status.Should().Be(TransferMigrationStatuses.Failed);
        jobs.Verify(j => j.StartMigrationStepAsync(It.IsAny<TransferMigrationPlan>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
