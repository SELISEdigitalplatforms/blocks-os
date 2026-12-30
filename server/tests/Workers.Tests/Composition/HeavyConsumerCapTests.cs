using Blocks.Genesis;
using Blocks.Hosting.Workers;
using Data.Worker.Consumers.Schemas;
using DataGateway.DomainService.Models.Events;
using FluentAssertions;
using Localization.DomainService.Shared.Events;
using Localization.Worker.Consumers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Workers.Tests.Composition;

/// <summary>
/// In the merged worker Genesis applies one concurrency setting to every queue, so each heavy consumer runs inside a
/// per-kind <see cref="HeavyJobGate"/>. The real consumers need storage, so the cap is proven at the consumer boundary
/// with a blocking inner job, and the registrations are checked to put each heavy event behind its gate.
/// </summary>
public class HeavyConsumerCapTests
{
    // Heavy consumers and their kinds (assistant: already capped by IAssistantConcurrencyGate, not listed).
    public static readonly Dictionary<string, Type> EventByKind = new()
    {
        ["GenerateUilmFiles"] = typeof(GenerateUilmFilesEvent),
        ["TranslateAll"] = typeof(TranslateAllEvent),
        ["UilmImport"] = typeof(UilmImportEvent),
        ["UilmImportAnalysis"] = typeof(Localization.DomainService.Shared.Events.UilmImportAnalysisEvent),
        ["UilmExport"] = typeof(UilmExportEvent),
        ["EnvironmentDataMigration"] = typeof(Localization.DomainService.Shared.Events.EnvironmentDataMigrationEvent),
        ["SchemaImport"] = typeof(SchemaImportEvent),
        ["SchemaExport"] = typeof(SchemaExportEvent),
        ["SchemaDataExport"] = typeof(SchemaDataExportEvent),
        ["DataImport"] = typeof(DataImportEvent),
    };

    public static TheoryData<string> Kinds => new(EventByKind.Keys);

    private static ServiceCollection Registrations(IDictionary<string, string?>? config = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(config ?? new Dictionary<string, string?>()).Build());
        services.AddHeavyLocalizationConsumers();
        services.AddHeavySchemaConsumers();
        return services;
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Heavy_consumer_is_registered_behind_its_gate(string kind)
    {
        var eventType = EventByKind[kind];
        var services = Registrations();

        var descriptor = services.Single(d => d.ServiceType == typeof(IConsumer<>).MakeGenericType(eventType));
        // Genesis's RoutingTable reads ImplementationType only; a factory registration would be dropped as "No consumer found".
        descriptor.ImplementationFactory.Should().BeNull();
        descriptor.ImplementationType.Should().NotBeNull();
        descriptor.ImplementationType!.Should().BeAssignableTo(typeof(IConsumer<>).MakeGenericType(eventType));
        descriptor.ImplementationType.IsGenericType.Should().BeTrue();
        descriptor.ImplementationType.GetGenericTypeDefinition().Should().Be(typeof(GatedConsumer<,>));
        services.Should().ContainSingle(d => d.IsKeyedService && Equals(d.ServiceKey, kind) && d.ServiceType == typeof(HeavyJobGate));
    }

    [Fact]
    public void Genesis_routing_table_finds_a_route_for_each_heavy_event()
    {
        var routes = new RoutingTable(Registrations()).Routes;

        foreach (var eventType in EventByKind.Values)
            routes.Should().ContainKey(eventType.Name);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Gate_defaults_to_two_and_reads_the_configured_max(string kind)
    {
        using var defaults = Registrations().BuildServiceProvider();
        defaults.GetRequiredKeyedService<HeavyJobGate>(kind).Max.Should().Be(2);

        using var configured = Registrations(new Dictionary<string, string?> { [$"Worker:HeavyJobs:{kind}:Max"] = "1" }).BuildServiceProvider();
        configured.GetRequiredKeyedService<HeavyJobGate>(kind).Max.Should().Be(1);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("two")]
    [InlineData("1.5")]
    public async Task A_bad_max_stops_the_host_at_start_naming_the_setting(string value)
    {
        // Without the check a bad value fails only when the first heavy message arrives, and Genesis's dispatcher logs
        // and drops that message (no redelivery).
        using var provider = Registrations(new Dictionary<string, string?> { ["Worker:HeavyJobs:UilmImport:Max"] = value }).BuildServiceProvider();
        var check = provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<HeavyJobGateCheck>().Single();

        var thrown = await check.Invoking(c => c.StartAsync(CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>();
        thrown.Which.Message.Should().Be($"Worker:HeavyJobs:UilmImport:Max is '{value}': it must be a whole number of 1 or more.");
    }

    [Fact]
    public void Data_transfer_jobs_run_behind_their_gate_with_a_default_cap_of_two()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddGatedConsumer<Blocks.DataTransfer.Jobs.DataTransferJobMessage, Logic.Worker.Consumers.DataTransfer.DataTransferJobConsumer>(
            Blocks.DataTransfer.Jobs.DataTransferQueues.GateKind);

        var descriptor = services.Single(d => d.ServiceType == typeof(IConsumer<Blocks.DataTransfer.Jobs.DataTransferJobMessage>));
        descriptor.ImplementationType!.GetGenericTypeDefinition().Should().Be(typeof(GatedConsumer<,>));
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredKeyedService<HeavyJobGate>("DataTransfer").Max.Should().Be(2);
    }

    [Fact]
    public async Task Good_or_missing_max_values_start()
    {
        using var provider = Registrations(new Dictionary<string, string?> { ["Worker:HeavyJobs:SchemaExport:Max"] = "5" }).BuildServiceProvider();

        var checks = provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<HeavyJobGateCheck>().ToList();
        checks.Should().ContainSingle("the check is registered once, however many kinds there are");
        await checks[0].Invoking(c => c.StartAsync(CancellationToken.None)).Should().NotThrowAsync();
        provider.GetRequiredKeyedService<HeavyJobGate>("SchemaExport").Max.Should().Be(5);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Heavy_consumer_runs_at_most_the_cap(string kind)
    {
        var inner = new BlockingConsumer();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddGatedConsumer<TestEvent, BlockingConsumer>(kind);
        services.AddSingleton(inner);
        using var provider = services.BuildServiceProvider();
        var consumer = provider.GetRequiredService<IConsumer<TestEvent>>();

        var first = consumer.Consume(new TestEvent());
        var second = consumer.Consume(new TestEvent());
        var third = consumer.Consume(new TestEvent());

        await inner.WaitUntilRunning(2);
        await Task.Delay(100);
        inner.Running.Should().Be(2, "the third message waits for a free slot");
        inner.Started.Should().Be(2);

        inner.ReleaseOne();
        await inner.WaitUntilStarted(3);
        inner.MaxRunning.Should().Be(2);

        inner.ReleaseOne();
        inner.ReleaseOne();
        await Task.WhenAll(first, second, third).WaitAsync(TimeSpan.FromSeconds(5));
        inner.MaxRunning.Should().Be(2);
    }

    [Fact]
    public async Task A_bad_data_import_max_stops_the_host_naming_its_setting_H12()
    {
        using var provider = Registrations(new Dictionary<string, string?> { ["Worker:HeavyJobs:DataImport:Max"] = "0" }).BuildServiceProvider();
        var check = provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<HeavyJobGateCheck>().Single();

        var thrown = await check.Invoking(c => c.StartAsync(CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>();
        thrown.Which.Message.Should().Be("Worker:HeavyJobs:DataImport:Max is '0': it must be a whole number of 1 or more.");
    }

    [Fact]
    public async Task Full_data_import_gate_holds_a_third_import_but_not_the_other_kinds_H12()
    {
        using var provider = Registrations().BuildServiceProvider();
        var imports = provider.GetRequiredKeyedService<HeavyJobGate>("DataImport");
        using var release = new SemaphoreSlim(0);
        var running = new[] { imports.RunAsync(() => release.WaitAsync()), imports.RunAsync(() => release.WaitAsync()) };
        var queued = imports.RunAsync(() => Task.CompletedTask);

        await provider.GetRequiredKeyedService<HeavyJobGate>("SchemaDataExport").RunAsync(() => Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(2));
        await provider.GetRequiredKeyedService<HeavyJobGate>("SchemaImport").RunAsync(() => Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(2));
        queued.IsCompleted.Should().BeFalse("the third import waits for a free slot of its own kind (default 2 per pod)");

        release.Release(2);
        await Task.WhenAll([.. running, queued]).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_bad_schema_data_export_max_stops_the_host_naming_its_setting_C14()
    {
        using var provider = Registrations(new Dictionary<string, string?> { ["Worker:HeavyJobs:SchemaDataExport:Max"] = "0" }).BuildServiceProvider();
        var check = provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<HeavyJobGateCheck>().Single();

        var thrown = await check.Invoking(c => c.StartAsync(CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>();
        thrown.Which.Message.Should().Be("Worker:HeavyJobs:SchemaDataExport:Max is '0': it must be a whole number of 1 or more.");
    }

    [Fact]
    public async Task Full_schema_data_export_gate_does_not_hold_schema_exports_or_imports_C13()
    {
        using var provider = Registrations().BuildServiceProvider();
        var dataExports = provider.GetRequiredKeyedService<HeavyJobGate>("SchemaDataExport");
        using var release = new SemaphoreSlim(0);
        var running = new[] { dataExports.RunAsync(() => release.WaitAsync()), dataExports.RunAsync(() => release.WaitAsync()) };
        var queued = dataExports.RunAsync(() => Task.CompletedTask);

        await provider.GetRequiredKeyedService<HeavyJobGate>("SchemaExport").RunAsync(() => Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(2));
        await provider.GetRequiredKeyedService<HeavyJobGate>("SchemaImport").RunAsync(() => Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(2));
        queued.IsCompleted.Should().BeFalse("the third data export waits for a free slot of its own kind");

        release.Release(2);
        await Task.WhenAll([.. running, queued]).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Failed_job_frees_its_slot()
    {
        var gate = new HeavyJobGate(1);
        var act = () => gate.RunAsync(() => throw new InvalidOperationException("boom"));
        await act.Should().ThrowAsync<InvalidOperationException>();

        await gate.RunAsync(() => Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(2));
    }

    public sealed class TestEvent;

    public sealed class BlockingConsumer : IConsumer<TestEvent>
    {
        private readonly SemaphoreSlim _release = new(0);
        private int _running, _started, _max;

        public int Running => Volatile.Read(ref _running);
        public int Started => Volatile.Read(ref _started);
        public int MaxRunning => Volatile.Read(ref _max);

        public async Task Consume(TestEvent context)
        {
            var now = Interlocked.Increment(ref _running);
            Interlocked.Increment(ref _started);
            int seen;
            while (now > (seen = Volatile.Read(ref _max)) && Interlocked.CompareExchange(ref _max, now, seen) != seen) { }
            try { await _release.WaitAsync(); }
            finally { Interlocked.Decrement(ref _running); }
        }

        public void ReleaseOne() => _release.Release();
        public Task WaitUntilRunning(int n) => Poll(() => Running >= n);
        public Task WaitUntilStarted(int n) => Poll(() => Started >= n);

        private static async Task Poll(Func<bool> condition)
        {
            var until = DateTime.UtcNow.AddSeconds(5);
            while (!condition())
            {
                if (DateTime.UtcNow > until) throw new TimeoutException();
                await Task.Delay(10);
            }
        }
    }
}
