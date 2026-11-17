using Blocks.DataAccess;
using Blocks.Genesis;
using Blocks.Genesis.Entities.Os;
using FluentAssertions;
using Identifier.DomainService.Shared.Dtos;
using MongoDB.Driver;
using Moq;
using Os.Worker.Consumers.Identifier;

namespace Workers.Tests.OsHost;

/// <summary>
/// Moved from the old os XUnitTest OsRepositoryDenialTests. With the data access denying the edit, the consumer
/// must not touch the collection (a strict mock: any use throws).
/// </summary>
public class UpdateResourceUsageConsumerDenialTests
{
    [Fact]
    public async Task Denied_does_not_write()
    {
        var collection = new Mock<IMongoCollection<ResourceLimit>>(MockBehavior.Strict);
        var database = new Mock<IMongoDatabase>();
        database.Setup(d => d.GetCollection<ResourceLimit>(It.IsAny<string>(), null)).Returns(collection.Object);
        var provider = new Mock<IDbContextProvider>();
        provider.Setup(p => p.GetDatabase(It.IsAny<string>())).Returns(database.Object);

        var dataAccess = new Mock<IBlocksDataAccess>(MockBehavior.Strict);
        dataAccess
            .Setup(d => d.EditFilterAsync(OsSchemas.ResourceLimit, It.IsAny<FilterDefinition<ResourceLimit>>(), It.IsAny<string>(), "t"))
            .ReturnsAsync((FilterDefinition<ResourceLimit>?)null);

        var consumer = new UpdateResourceUsageConsumer(provider.Object, dataAccess.Object);

        await FluentActions.Invoking(() => consumer.Consume(new UpdateResourceUsageCommand_Identifier { TenantId = "t", Resource = "r", Amount = 1 }))
            .Should().NotThrowAsync();

        dataAccess.VerifyAll();
        collection.VerifyNoOtherCalls();
    }
}
