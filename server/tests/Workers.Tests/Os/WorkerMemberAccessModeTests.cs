using Blocks.Genesis;
using Blocks.Hosting.Configuration;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Workers.Tests.OsHost;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class MemberAccessModeEnvironmentCollection
{
    public const string Name = "MemberAccessMode environment variable";
}

/// <summary>
/// SPEC37 H17 / C16: the worker host takes <c>MemberAccessMode</c> from configuration (the service's secret document), as
/// the Api does, so the rows it creates for invited people follow the same mode. The variable is process-wide, so these
/// tests run alone and restore it.
/// </summary>
[Collection(MemberAccessModeEnvironmentCollection.Name)]
public sealed class WorkerMemberAccessModeTests : IDisposable
{
    private readonly string? _before = Environment.GetEnvironmentVariable(MemberAccessModeSetting.Key);

    public WorkerMemberAccessModeTests() => Environment.SetEnvironmentVariable(MemberAccessModeSetting.Key, null);

    public void Dispose() => Environment.SetEnvironmentVariable(MemberAccessModeSetting.Key, _before);

    private static Action<IMongoDatabase> Document(string? mode) => database =>
    {
        var value = new BsonDocument { { "PeriodicPingConfiguration", new BsonDocument { { "Enabled", "false" } } } };
        if (mode is not null) value.Add(MemberAccessModeSetting.Key, mode);
        database.GetCollection<BsonDocument>("KeyValueStores").InsertOne(new BsonDocument
        {
            { "Key", ServiceSecretDocument.Key },
            { "Value", value },
        });
    };

    [Fact]
    public void The_mode_in_the_secret_document_is_the_workers_mode()
    {
        using var host = WorkerHostFactory.BuildFor<global::Worker.Program>(Document("Audit"));

        Environment.GetEnvironmentVariable(MemberAccessModeSetting.Key).Should().Be("Audit");
        MemberAccessSettings.Resolve().Mode.Should().Be(MemberAccessMode.Audit);
    }

    [Fact]
    public void Without_a_configured_mode_the_worker_stays_off()
    {
        using var host = WorkerHostFactory.BuildFor<global::Worker.Program>(Document(null));

        Environment.GetEnvironmentVariable(MemberAccessModeSetting.Key).Should().BeNull();
        MemberAccessSettings.Resolve().Mode.Should().Be(MemberAccessMode.Off);
    }

    [Fact]
    public void A_pod_environment_variable_still_wins()
    {
        Environment.SetEnvironmentVariable(MemberAccessModeSetting.Key, "Enforce");

        using var host = WorkerHostFactory.BuildFor<global::Worker.Program>(Document("Audit"));

        MemberAccessSettings.Resolve().Mode.Should().Be(MemberAccessMode.Enforce);
    }
}
