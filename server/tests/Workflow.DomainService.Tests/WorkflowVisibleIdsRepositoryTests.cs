using Blocks.DataAccess;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using Workflow.DomainService.Repositories;

namespace Workflow.DomainService.Tests;

/// <summary>
/// <c>GetVisibleWorkflowIdsAsync</c> (spec #284 6.3): the ids the caller may read, through the read policy; only the ids
/// are projected.
/// </summary>
public sealed class WorkflowVisibleIdsRepositoryTests
{
    private readonly Mock<IBlocksDataAccess> _access = new();
    private readonly Mock<IMongoCollection<WorkflowEntity>> _collection = new();
    private readonly WorkflowRepository _sut;
    private FilterDefinition<WorkflowEntity>? _askedFilter;
    private FilterDefinition<WorkflowEntity>? _queriedFilter;

    public WorkflowVisibleIdsRepositoryTests()
    {
        var provider = new Mock<IDbContextProvider>();
        provider.Setup(p => p.GetCollection<WorkflowEntity>("t1", "Workflows")).Returns(_collection.Object);
        _sut = new WorkflowRepository(provider.Object, _access.Object);
        _collection.Setup(c => c.FindAsync(It.IsAny<FilterDefinition<WorkflowEntity>>(), It.IsAny<FindOptions<WorkflowEntity, string>>(), It.IsAny<CancellationToken>()))
            .Callback((FilterDefinition<WorkflowEntity> filter, FindOptions<WorkflowEntity, string> _, CancellationToken _) => _queriedFilter = filter)
            .ReturnsAsync(() =>
            {
                var cursor = new Mock<IAsyncCursor<string>>();
                cursor.SetupGet(c => c.Current).Returns(["w1", "w2"]);
                cursor.SetupSequence(c => c.MoveNextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true).ReturnsAsync(false);
                return cursor.Object;
            });
    }

    private void Grant(bool granted, FilterDefinition<WorkflowEntity>? scoped = null) =>
        _access.Setup(a => a.ReadAsync(LogicSchemas.WorkflowEntity, It.IsAny<FilterDefinition<WorkflowEntity>>(), It.IsAny<string>(), "t1", It.IsAny<bool>()))
            .Callback((string _, FilterDefinition<WorkflowEntity> filter, string _, string _, bool _) => _askedFilter = filter)
            .ReturnsAsync((string _, FilterDefinition<WorkflowEntity> filter, string _, string _, bool _) =>
                new ReadScope<WorkflowEntity>(granted, scoped ?? filter, null));

    private static string Render(FilterDefinition<WorkflowEntity> filter) =>
        filter.Render(new RenderArgs<WorkflowEntity>(BsonSerializer.SerializerRegistry.GetSerializer<WorkflowEntity>(), BsonSerializer.SerializerRegistry)).ToString();

    [Fact]
    public async Task IdsAreAskedThroughTheReadPolicyAndQueriedWithItsFilterAsync()
    {
        var scoped = Builders<WorkflowEntity>.Filter.Eq(w => w.Name, "scoped");
        Grant(true, scoped);

        var ids = await _sut.GetVisibleWorkflowIdsAsync("t1", ["w1", "w2", "w3"], null);

        ids.Should().Equal("w1", "w2");
        Render(_askedFilter!).Should().Contain("\"$in\" : [\"w1\", \"w2\", \"w3\"]");
        _queriedFilter.Should().BeSameAs(scoped);
    }

    [Fact]
    public async Task AllHasNoIdFilterAsync()
    {
        Grant(true);

        await _sut.GetVisibleWorkflowIdsAsync("t1", null, null);

        Render(_askedFilter!).Should().NotContain("$in");
    }

    [Fact]
    public async Task ErrorTriggerFilterIsAddedOnRequestAsync()
    {
        Grant(true);

        await _sut.GetVisibleWorkflowIdsAsync("t1", ["w1"], true);

        Render(_askedFilter!).Should().Contain("errorTrigger").And.Contain("$in");
    }

    [Fact]
    public async Task DeniedReturnsNothingWithoutQueryingAsync()
    {
        Grant(false);

        var ids = await _sut.GetVisibleWorkflowIdsAsync("t1", ["w1"], null);

        ids.Should().BeEmpty();
        _queriedFilter.Should().BeNull();
    }
}
