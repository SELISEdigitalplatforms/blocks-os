using Blocks.DataTransfer.Jobs;
using Blocks.Genesis;
using Blocks.Notifications;
using FluentAssertions;
using Logic.Worker.Consumers.DataTransfer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MongoDB.Bson;

namespace Workers.Tests.LogicHost;

/// <summary>The gated (singleton) consumer opens one scope per message and runs the scoped job runner in it.</summary>
public class DataTransferJobConsumerTests
{
    /// <summary>A scoped store that records its scope and its disposal: no job is found, so the runner stops at once.</summary>
    private sealed class ScopedStore(List<ScopedStore> created) : IDataTransferJobStore, IDisposable
    {
        public bool Disposed { get; private set; }
        public List<string> Asked { get; } = [];

        public void Dispose() => Disposed = true;

        public Task<DataTransferJob?> GetAsync(string jobId, string userId, CancellationToken ct)
        {
            created.Add(this);
            Asked.Add(jobId);
            return Task.FromResult<DataTransferJob?>(null);
        }

        public Task InsertAsync(DataTransferJob job, CancellationToken ct) => Task.CompletedTask;
        public Task SaveAsync(DataTransferJob job, CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<DataTransferJob>> GetExportsToExpireAsync(DateTime now, CancellationToken ct) => throw new NotSupportedException();
        public Task<long> DeleteImportsCreatedBeforeAsync(DateTime cutoff, CancellationToken ct) => throw new NotSupportedException();
        public Task InsertAuditAsync(BsonDocument audit, CancellationToken ct) => Task.CompletedTask;
    }

    [Fact]
    public async Task Two_messages_run_in_two_scopes_each_disposed()
    {
        var created = new List<ScopedStore>();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton(Mock.Of<IBuiltInNotificationSender>());
        services.AddSingleton(Mock.Of<ITransferFileStore>());
        services.AddSingleton(Mock.Of<Blocks.DataTransfer.IDataTransferHelper>());
        services.AddScoped<IDataTransferJobStore>(_ => new ScopedStore(created));
        services.AddDataTransferJobs();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var consumer = new DataTransferJobConsumer(provider.GetRequiredService<IServiceScopeFactory>());

        await consumer.Consume(new DataTransferJobMessage { JobId = "j1" });
        await consumer.Consume(new DataTransferJobMessage { JobId = "j2" });

        created.Should().HaveCount(2);
        created[0].Should().NotBeSameAs(created[1]);
        created.Select(s => s.Asked.Single()).Should().Equal("j1", "j2");
        created.Should().OnlyContain(s => s.Disposed);
    }
}
