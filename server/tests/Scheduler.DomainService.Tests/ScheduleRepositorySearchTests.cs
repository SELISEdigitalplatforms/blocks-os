using Blocks.Genesis;
using Blocks.Genesis.Entities.Logic;
using Blocks.TestSupport;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using Scheduler.DomainService.Repositories;

namespace Scheduler.DomainService.Tests
{
    /// <summary>The schedule list's search is the typed text, never a pattern.</summary>
    public class ScheduleRepositorySearchTests
    {
        [Theory]
        [InlineData("night", "night")]
        [InlineData("[", @"\[")]
        [InlineData(".*", @"\.\*")]
        [InlineData("Nightly (EU)", @"Nightly\ \(EU\)")]
        public async Task The_search_key_is_escaped(string typed, string pattern)
        {
            FilterDefinition<Schedule>? sent = null;
            var cursor = new Mock<IAsyncCursor<Schedule>>();
            var collection = new Mock<IMongoCollection<Schedule>>();
            collection.Setup(c => c.CountDocumentsAsync(It.IsAny<FilterDefinition<Schedule>>(), It.IsAny<CountOptions>(), It.IsAny<CancellationToken>()))
                .Callback((FilterDefinition<Schedule> filter, CountOptions _, CancellationToken _) => sent = filter)
                .ReturnsAsync(0);
            collection.Setup(c => c.FindAsync(It.IsAny<FilterDefinition<Schedule>>(), It.IsAny<FindOptions<Schedule, Schedule>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(cursor.Object);
            var provider = new Mock<IDbContextProvider>();
            provider.Setup(p => p.GetCollection<Schedule>("Schedules")).Returns(collection.Object);

            await new ScheduleRepository(Mock.Of<ILogger<ScheduleRepository>>(), provider.Object, new BlocksSecret(),
                new PassThroughBlocksDataAccess(), TestTenantDbKeys.NoKey()).GetAllAsync(typed, 0, 10);

            var regex = sent!.Render(new RenderArgs<Schedule>(BsonSerializer.LookupSerializer<Schedule>(), BsonSerializer.SerializerRegistry))["Name"].AsBsonRegularExpression;
            regex.Pattern.Should().Be(pattern);
            regex.Options.Should().Be("i");
        }
    }
}
