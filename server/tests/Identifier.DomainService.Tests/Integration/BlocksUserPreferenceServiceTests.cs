using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Blocks.Genesis;
using Blocks.TestSupport;
using FluentAssertions;
using Identifier.DomainService.Preference;
using Identifier.DomainService.Preference.Services;
using MongoDB.Driver;
using Moq;

namespace Identifier.DomainService.Tests.Integration
{
    /// <summary>BlocksUserPreference against a real root database's BlocksUserPreferences collection.</summary>
    [Collection(MongoIntegrationCollection.Name)]
    public class BlocksUserPreferenceServiceTests
    {
        private const string Layout = "{\"favorites\":[\"separator-os/logs\"],\"appOrder\":[]}";
        private const string OtherLayout = "{\"favorites\":[],\"appOrder\":[\"sep-agents\"]}";

        private readonly MongoIntegrationFixture _fixture;
        private readonly Mock<IKeyValueStore> _legacyStore = new();

        public BlocksUserPreferenceServiceTests(MongoIntegrationFixture fixture)
        {
            _fixture = fixture;
        }

        private BlocksUserPreferenceService NewService()
        {
            var secret = new Mock<IBlocksSecret>();
            secret.SetupGet(s => s.DatabaseConnectionString).Returns("mongodb://localhost:27017");
            secret.SetupGet(s => s.RootDatabaseName).Returns("BlocksRootDb");
            return new BlocksUserPreferenceService(_fixture.DbContextProvider, secret.Object, _legacyStore.Object, new SaveBlocksUserPreferenceRequestValidator());
        }

        private IMongoCollection<BlocksUserPreference> Preferences() =>
            _fixture.Collection<BlocksUserPreference>(BlocksUserPreference.CollectionName);

        private static string NewUser() => "user-" + Guid.NewGuid().ToString("N");

        private async Task<BlocksUserPreference[]> Stored(string userId) =>
            (await Preferences().Find(p => p.UserId == userId).ToListAsync()).ToArray();

        [Fact]
        public async Task SaveAsync_WritesTheCallersDocumentToBlocksUserPreferences()
        {
            var user = NewUser();
            using var _ = new BlocksTestContext(userId: user, impersonated: true);

            var response = await NewService().SaveAsync(new SaveBlocksUserPreferenceRequest { Key = BlocksUserPreferenceKeys.SidebarLayout, Value = Layout });

            response.IsSuccess.Should().BeTrue();
            var stored = (await Stored(user)).Should().ContainSingle().Subject;
            stored.Key.Should().Be("sidebar-layout");
            stored.Value.Should().Be(Layout);
            stored.ItemId.Should().NotBeNullOrEmpty();
            stored.CreateDate.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
            // Nothing goes to the key-value store any more.
            _legacyStore.Verify(s => s.SetAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task SaveAsync_ReplacesTheValueInTheSameDocument()
        {
            var user = NewUser();
            using var _ = new BlocksTestContext(userId: user);
            var service = NewService();

            await service.SaveAsync(new SaveBlocksUserPreferenceRequest { Key = BlocksUserPreferenceKeys.SidebarLayout, Value = Layout });
            var first = (await Stored(user)).Single();
            await service.SaveAsync(new SaveBlocksUserPreferenceRequest { Key = BlocksUserPreferenceKeys.SidebarLayout, Value = OtherLayout });

            var stored = (await Stored(user)).Should().ContainSingle().Subject;
            stored.ItemId.Should().Be(first.ItemId);
            stored.Value.Should().Be(OtherLayout);
            stored.CreateDate.Should().BeCloseTo(first.CreateDate, TimeSpan.FromMilliseconds(1));
            stored.LastUpdatedDate.Should().BeOnOrAfter(first.LastUpdatedDate);
        }

        [Fact]
        public async Task SaveAsync_KeepsOneDocumentPerKey()
        {
            var user = NewUser();
            using var _ = new BlocksTestContext(userId: user);
            var service = NewService();

            await service.SaveAsync(new SaveBlocksUserPreferenceRequest { Key = BlocksUserPreferenceKeys.SidebarLayout, Value = Layout });
            await service.SaveAsync(new SaveBlocksUserPreferenceRequest { Key = BlocksUserPreferenceKeys.LanguageView("p1"), Value = "{}" });

            (await Stored(user)).Select(p => p.Key).Should().BeEquivalentTo("sidebar-layout", "language-view:p1");
        }

        [Fact]
        public async Task SaveAsync_ConcurrentFirstSaves_LeaveOneDocument()
        {
            var user = NewUser();
            using var _ = new BlocksTestContext(userId: user);
            var service = NewService();

            var saves = Enumerable.Range(0, 8).Select(_ =>
                service.SaveAsync(new SaveBlocksUserPreferenceRequest { Key = BlocksUserPreferenceKeys.SidebarLayout, Value = Layout }));
            var responses = await Task.WhenAll(saves);

            responses.Should().OnlyContain(r => r.IsSuccess);
            (await Stored(user)).Should().ContainSingle();
        }

        [Fact]
        public async Task SaveAsync_CreatesAUniqueIndexOnUserAndKey()
        {
            using var _ = new BlocksTestContext(userId: NewUser());
            await NewService().SaveAsync(new SaveBlocksUserPreferenceRequest { Key = BlocksUserPreferenceKeys.SidebarLayout, Value = Layout });

            var indexes = await (await Preferences().Indexes.ListAsync()).ToListAsync();
            var index = indexes.Single(i => i["name"] == "UserId_Key_unique");
            index["unique"].AsBoolean.Should().BeTrue();
        }

        [Fact]
        public async Task GetAsync_ReadsTheCallersValueOnly()
        {
            var user = NewUser();
            var someoneElse = NewUser();
            using (new BlocksTestContext(userId: someoneElse))
                await NewService().SaveAsync(new SaveBlocksUserPreferenceRequest { Key = BlocksUserPreferenceKeys.SidebarLayout, Value = OtherLayout });
            using var _ = new BlocksTestContext(userId: user);
            await NewService().SaveAsync(new SaveBlocksUserPreferenceRequest { Key = BlocksUserPreferenceKeys.SidebarLayout, Value = Layout });

            var response = await NewService().GetAsync(new GetBlocksUserPreferenceRequest { Key = BlocksUserPreferenceKeys.SidebarLayout });

            response.IsSuccess.Should().BeTrue();
            response.Value.Should().Be(Layout);
        }

        [Fact]
        public async Task GetAsync_FallsBackToAValueSavedInTheKeyValueStoreBefore()
        {
            var user = NewUser();
            using var _ = new BlocksTestContext(userId: user);
            _legacyStore
                .Setup(s => s.GetAsync<string>(BlocksUserPreferenceService.LegacyStoreKey(user, "sidebar-layout"), false, It.IsAny<CancellationToken>()))
                .ReturnsAsync(Layout);

            var response = await NewService().GetAsync(new GetBlocksUserPreferenceRequest { Key = BlocksUserPreferenceKeys.SidebarLayout });

            response.Value.Should().Be(Layout);
            // Root store only, even while impersonating a project.
            _legacyStore.Verify(s => s.GetAsync<string>(It.IsAny<string>(), true, It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task GetAsync_PrefersTheCollectionOverTheKeyValueStore()
        {
            var user = NewUser();
            using var _ = new BlocksTestContext(userId: user);
            _legacyStore
                .Setup(s => s.GetAsync<string>(It.IsAny<string>(), false, It.IsAny<CancellationToken>()))
                .ReturnsAsync(OtherLayout);
            await NewService().SaveAsync(new SaveBlocksUserPreferenceRequest { Key = BlocksUserPreferenceKeys.SidebarLayout, Value = Layout });

            var response = await NewService().GetAsync(new GetBlocksUserPreferenceRequest { Key = BlocksUserPreferenceKeys.SidebarLayout });

            response.Value.Should().Be(Layout);
            _legacyStore.Verify(s => s.GetAsync<string>(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task GetAsync_WhenNeverSaved_SucceedsWithNoValue()
        {
            using var _ = new BlocksTestContext(userId: NewUser());

            var response = await NewService().GetAsync(new GetBlocksUserPreferenceRequest { Key = BlocksUserPreferenceKeys.SidebarLayout });

            response.IsSuccess.Should().BeTrue();
            response.Value.Should().BeNull();
        }
    }
}
