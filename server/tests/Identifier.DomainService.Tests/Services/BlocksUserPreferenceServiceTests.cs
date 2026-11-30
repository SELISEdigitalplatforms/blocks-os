using System.Threading;
using System.Threading.Tasks;
using Blocks.Genesis;
using Identifier.DomainService.Preference;
using Identifier.DomainService.Preference.Services;
using FluentAssertions;
using Moq;
using Blocks.TestSupport;

namespace Identifier.DomainService.Tests.Services
{
    /// <summary>
    /// The request rules, which never reach the database. Where values are kept is covered by
    /// <c>Integration/BlocksUserPreferenceServiceTests</c> against a real BlocksUserPreferences collection.
    /// </summary>
    public class BlocksUserPreferenceServiceTests
    {
        private const string Layout = "{\"favorites\":[\"separator-os/logs\"],\"appOrder\":[]}";

        private readonly Mock<IDbContextProvider> _db = new(MockBehavior.Strict);
        private readonly Mock<IKeyValueStore> _legacyStore = new(MockBehavior.Strict);

        private BlocksUserPreferenceService Service() =>
            new(_db.Object, Mock.Of<IBlocksSecret>(), _legacyStore.Object, new SaveBlocksUserPreferenceRequestValidator());

        [Fact]
        public void LegacyStoreKey_NamesTheUserAndTheSetting()
        {
            BlocksUserPreferenceService.LegacyStoreKey("user-7", BlocksUserPreferenceKeys.SidebarLayout)
                .Should().Be("user-preference::user-7::sidebar-layout");
        }

        [Fact]
        public async Task GetAsync_RejectsAnUnknownKeyWithoutReading()
        {
            using var _ = new BlocksTestContext();

            var response = await Service().GetAsync(new GetBlocksUserPreferenceRequest { Key = "project-access-catalog" });

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("Key");
            _db.VerifyNoOtherCalls();
            _legacyStore.VerifyNoOtherCalls();
        }

        [Theory]
        [InlineData("language-view:")]
        [InlineData("language-view")]
        [InlineData("language-view:a::b")]
        [InlineData("language-view:a/b")]
        [InlineData("language-view:a b")]
        [InlineData("Language-View:abc")]
        public async Task GetAsync_RejectsAMalformedLanguageViewKey(string key)
        {
            using var _ = new BlocksTestContext();

            var response = await Service().GetAsync(new GetBlocksUserPreferenceRequest { Key = key });

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("Key");
            _db.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task GetAsync_WithoutASignedInUser_ReadsNothing()
        {
            var response = await Service().GetAsync(new GetBlocksUserPreferenceRequest { Key = BlocksUserPreferenceKeys.SidebarLayout });

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("user");
            _db.VerifyNoOtherCalls();
        }

        [Theory]
        [InlineData("", Layout, "Key")]
        [InlineData("not-a-preference", Layout, "Key")]
        [InlineData(BlocksUserPreferenceKeys.SidebarLayout, "", "Value")]
        [InlineData(BlocksUserPreferenceKeys.SidebarLayout, "{not json", "Value")]
        public async Task SaveAsync_RejectsAnInvalidRequestWithoutWriting(string key, string value, string field)
        {
            using var _ = new BlocksTestContext();

            var response = await Service().SaveAsync(new SaveBlocksUserPreferenceRequest { Key = key, Value = value });

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey(field);
            _db.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task SaveAsync_RejectsAValueOverTheSizeLimit()
        {
            using var _ = new BlocksTestContext();
            var tooLong = "\"" + new string('a', BlocksUserPreferenceKeys.MaxValueLength) + "\"";

            var response = await Service().SaveAsync(new SaveBlocksUserPreferenceRequest { Key = BlocksUserPreferenceKeys.SidebarLayout, Value = tooLong });

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("Value");
            _db.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task SaveAsync_WithoutASignedInUser_WritesNothing()
        {
            var response = await Service().SaveAsync(new SaveBlocksUserPreferenceRequest { Key = BlocksUserPreferenceKeys.SidebarLayout, Value = Layout });

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("user");
            _db.VerifyNoOtherCalls();
        }

        [Fact]
        public void IsKnown_CapsTheProjectKeyLength()
        {
            BlocksUserPreferenceKeys.IsKnown(BlocksUserPreferenceKeys.LanguageView(new string('a', 64))).Should().BeTrue();
            BlocksUserPreferenceKeys.IsKnown(BlocksUserPreferenceKeys.LanguageView(new string('a', 65))).Should().BeFalse();
        }
    }
}
