using FluentAssertions;
using Hangfire;
using Hangfire.Mongo;
using Microsoft.Extensions.DependencyInjection;
using Scheduler.DomainService.Services;
using Scheduler.DomainService.Utils;
using Workers.Tests.SchedulerHost;

namespace Workers.Tests.Composition;

/// <summary>
/// In the merged worker the scheduler part keeps its shared Hangfire storage (design §6): Mongo, database
/// <c>blocks_logic_scheduler</c>, never the in-memory storage the old scheduler had. In the scheduler collection: it
/// resolves Hangfire, whose log provider, activator and filters are process-wide.
/// </summary>
[Collection(SchedulerCollection.Name)]
public class MergedSchedulerStorageTests
{
    [Fact]
    public void Scheduler_uses_Mongo_storage_and_no_production_project_references_MemoryStorage()
    {
        using var built = WorkerHostFactory.BuildFor<global::Worker.Program>();
        try
        {
            var storage = built.Host.Services.GetRequiredService<JobStorage>();

            storage.Should().BeOfType<MongoStorage>();
            storage.ToString().Should().Contain(SchedulerHangfireStorage.DatabaseName);
        }
        finally
        {
            Hangfire.Logging.LogProvider.SetCurrentLogProvider(null);
            JobActivator.Current = new JobActivator();
            GlobalJobFilters.Filters.Remove(typeof(OccurrenceGuardFilter));
        }

        var server = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var production = Directory.EnumerateFiles(Path.Combine(server, "src"), "*.csproj", SearchOption.AllDirectories).ToList();
        production.Should().NotBeEmpty();
        production.Where(p => File.ReadAllText(p).Contains("Hangfire.MemoryStorage", StringComparison.Ordinal))
            .Should().BeEmpty("only test projects may reference the in-memory Hangfire storage");
    }
}
