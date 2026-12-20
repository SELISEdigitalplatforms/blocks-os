using FluentAssertions;
using Functions.DomainService.TenantApp.Workspace;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace Functions.DomainService.Tests.TenantApp
{
    /// <summary>The workspace indexes match the queries of the repositories, and a failed setup never fails a request.</summary>
    public sealed class WorkspaceIndexTests
    {
        private static string Render<T>(CreateIndexModel<T> model)
        {
            var registry = BsonSerializer.SerializerRegistry;
            return model.Keys.Render(new RenderArgs<T>(registry.GetSerializer<T>(), registry)).ToJson();
        }

        [Fact]
        public void Commits_IndexMatchesHistoryFilterAndSort()
        {
            var model = WorkspaceIndexes.Commits.Should().ContainSingle().Subject;
            model.Options.Name.Should().Be("ix_tenant_createdat_desc");
            Render(model).Should().Be(BsonDocument.Parse("{ TenantId: 1, CreatedAt: -1 }").ToJson());
        }

        [Fact]
        public void WorkingCopies_IndexMatchesTenantListFilter()
        {
            var model = WorkspaceIndexes.WorkingCopies.Should().ContainSingle().Subject;
            model.Options.Name.Should().Be("ix_tenant");
            Render(model).Should().Be(BsonDocument.Parse("{ TenantId: 1 }").ToJson());
        }

        [Fact]
        public async Task IndexGate_FailureDoesNotThrow_AndIsRetriedNextCall()
        {
            var gate = new TenantIndexGate(null);
            var calls = 0;
            Task Create() => ++calls == 1 ? Task.FromException(new MongoException("down")) : Task.CompletedTask;

            await gate.EnsureAsync("t1", Create, CancellationToken.None);
            await gate.EnsureAsync("t1", Create, CancellationToken.None);
            await gate.EnsureAsync("t1", Create, CancellationToken.None);

            calls.Should().Be(2);
        }
    }
}
