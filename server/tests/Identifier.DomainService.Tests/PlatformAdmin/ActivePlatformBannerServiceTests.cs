using System.Text.Json;
using FluentAssertions;
using Identifier.DomainService.PlatformAdmin.Banners;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using static Identifier.DomainService.Tests.PlatformAdmin.PlatformAdminTestContext;
using static Identifier.DomainService.Tests.PlatformAdmin.PlatformBannerTestData;

namespace Identifier.DomainService.Tests.PlatformAdmin
{
    /// <summary>
    /// The live banners any signed-in caller reads: the service and time filter, the order and the limit of 3, the fields
    /// it leaves out, and the per-instance 30-second cache (one database read per 30 s, cleared by this instance's
    /// writes, an unreachable database answered with an empty list).
    /// </summary>
    [Collection(MongoIntegrationCollection.Name)]
    public sealed class ActivePlatformBannerServiceTests : IDisposable
    {
        private const string ServiceError =
            "Service must be one of: blocks-os, blocks-iam, blocks-agents, blocks-release, blocks-utilities, blocks-studio.";

        private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

        private readonly MongoIntegrationFixture _fixture;
        private readonly string _rootDatabaseName = NewRootDatabaseName();
        private readonly TestClock _clock = new(Now);
        private readonly MemoryCache _cache = new(new MemoryCacheOptions());
        private readonly CountingDbContextProvider _provider;
        private readonly ListLogger<ActivePlatformBannerService> _logger = new();

        public ActivePlatformBannerServiceTests(MongoIntegrationFixture fixture)
        {
            _fixture = fixture;
            _provider = new CountingDbContextProvider(fixture.DbContextProvider);
        }

        public void Dispose() => _cache.Dispose();

        private ActivePlatformBannerService NewService() =>
            new(_provider, Secret(_rootDatabaseName).Object, _cache, _clock, _logger);

        private IMongoCollection<PlatformBanner> Banners =>
            _fixture.DbContextProvider.GetDatabase("mongodb://localhost:27017", _rootDatabaseName)
                .GetCollection<PlatformBanner>(PlatformBannerService.CollectionName);

        private static DateTime At(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

        private async Task<string[]> ActiveIdsAsync(string service)
        {
            var response = await NewService().GetActiveAsync(service);
            response.Outcome.Should().Be(PlatformBannerOutcome.Ok);
            response.IsSuccess.Should().BeTrue();
            return response.Banners.Select(b => b.Id).ToArray();
        }

        // ---- Filter, order, limit (H13, H14, C14, C15, E2, E8) ----

        [Fact]
        public async Task Only_banners_that_are_on_target_the_service_and_are_in_their_window_come_back_in_order()
        {
            await Banners.InsertManyAsync(
            [
                Stored("b1", 0),
                Stored("b2", 1, allApps: false, apps: ["blocks-os"]),
                Stored("b3", 2, allApps: false, apps: ["blocks-iam"], startsAt: At(2027, 1, 2)),
                Stored("b4", 3, enabled: false, allApps: false, apps: ["blocks-iam"]),
                Stored("b5", 4, allApps: false, apps: ["blocks-iam", "blocks-studio"], endsAt: At(2026, 12, 31)),
                Stored("b6", 5, allApps: false, apps: ["blocks-iam"], endsAt: At(2026, 12, 1)),
            ]);

            (await ActiveIdsAsync("blocks-iam")).Should().Equal("b1", "b5");
            (await ActiveIdsAsync("blocks-os")).Should().Equal("b1", "b2");
            (await ActiveIdsAsync("blocks-studio")).Should().Equal("b1", "b5");
            (await ActiveIdsAsync("blocks-agents")).Should().Equal("b1");
        }

        [Fact]
        public async Task At_most_the_first_three_live_banners_come_back()
        {
            await Banners.InsertManyAsync(
            [
                Stored("o0", 0, allApps: false, apps: ["blocks-os"]),
                Stored("o1", 1, allApps: false, apps: ["blocks-os"]),
                Stored("o2", 2),
                Stored("iam", 3, allApps: false, apps: ["blocks-iam"]),
                Stored("o4", 4, allApps: false, apps: ["blocks-os"]),
            ]);

            (await ActiveIdsAsync("blocks-os")).Should().Equal("o0", "o1", "o2");
        }

        [Theory]
        [InlineData("blocks-os")]
        [InlineData("blocks-iam")]
        [InlineData("blocks-agents")]
        [InlineData("blocks-release")]
        [InlineData("blocks-utilities")]
        [InlineData("blocks-studio")]
        public async Task A_banner_for_all_apps_comes_back_for_every_app(string service)
        {
            await Banners.InsertOneAsync(Stored("all", 0));

            (await ActiveIdsAsync(service)).Should().Equal("all");
        }

        [Fact]
        public async Task A_start_takes_effect_at_its_instant_and_an_end_removes_it_at_its_instant()
        {
            var now = Now.UtcDateTime;
            await Banners.InsertManyAsync(
            [
                Stored("starts-now", 0, startsAt: now),
                Stored("ends-now", 1, endsAt: now),
                Stored("starts-later", 2, startsAt: now.AddSeconds(1)),
                Stored("ends-later", 3, endsAt: now.AddSeconds(1)),
            ]);

            (await ActiveIdsAsync("blocks-os")).Should().Equal("starts-now", "ends-later");
        }

        // ---- Service (C10, E6) ----

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("  ")]
        [InlineData("blocks-data")]
        [InlineData("BLOCKS-OS")]
        public async Task A_missing_or_unknown_service_is_refused_without_a_read(string? service)
        {
            var response = await NewService().GetActiveAsync(service);

            response.Outcome.Should().Be(PlatformBannerOutcome.Invalid);
            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("Service").WhoseValue.Should().Be(ServiceError);
            _provider.Reads.Should().Be(0);
        }

        // ---- Fields (C17) ----

        [Fact]
        public async Task Each_banner_carries_only_the_fields_users_need()
        {
            var details = new PlatformBannerDetails { LinkText = "Learn more", Title = "What changes", Content = "**Today**", AutoOpen = false };
            var withDetails = Stored("with", 0, details: details);
            withDetails.Version = 3;
            withDetails.ReopenAfterHours = 24;
            withDetails.Type = PlatformBannerType.Warning;
            await Banners.InsertManyAsync([withDetails, Stored("without", 1, endsAt: At(2027, 1, 1))]);

            var response = await NewService().GetActiveAsync("blocks-os");

            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(response, WebJson));
            var banners = doc.RootElement.GetProperty("banners").EnumerateArray().ToList();
            banners.Should().HaveCount(2);
            foreach (var banner in banners)
            {
                banner.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("id", "version", "type", "message", "isClosable", "reopenAfterHours", "details");
            }

            banners[0].GetProperty("type").GetString().Should().Be("Warning");
            banners[0].GetProperty("version").GetInt32().Should().Be(3);
            banners[0].GetProperty("reopenAfterHours").GetInt32().Should().Be(24);
            banners[1].GetProperty("reopenAfterHours").ValueKind.Should().Be(JsonValueKind.Null);
            banners[0].GetProperty("details").EnumerateObject().Select(p => p.Name)
                .Should().BeEquivalentTo("linkText", "title", "content", "autoOpen");
            banners[0].GetProperty("details").GetProperty("content").GetString().Should().Be("**Today**");
            banners[1].GetProperty("details").ValueKind.Should().Be(JsonValueKind.Null);
        }

        // ---- Cache (H15, C11, E9) ----

        [Fact]
        public async Task The_database_is_read_once_per_30_seconds_while_the_time_filter_runs_on_every_request()
        {
            await Banners.InsertOneAsync(Stored("later", 0, startsAt: Now.UtcDateTime.AddSeconds(10)));

            (await ActiveIdsAsync("blocks-os")).Should().BeEmpty();
            for (var i = 0; i < 20; i++)
            {
                await ActiveIdsAsync("blocks-iam");
            }

            _provider.Reads.Should().Be(1);

            _clock.Advance(TimeSpan.FromSeconds(10));
            (await ActiveIdsAsync("blocks-os")).Should().Equal("later");
            _provider.Reads.Should().Be(1, "the start was applied to the cached list, not by reading again");

            await Banners.InsertOneAsync(Stored("new", 1));
            _clock.Advance(TimeSpan.FromSeconds(19));
            (await ActiveIdsAsync("blocks-os")).Should().Equal("later");
            _provider.Reads.Should().Be(1);

            _clock.Advance(TimeSpan.FromSeconds(1));
            (await ActiveIdsAsync("blocks-os")).Should().Equal("later", "new");
            _provider.Reads.Should().Be(2);
        }

        [Fact]
        public async Task Clearing_the_cache_makes_the_next_request_read_again()
        {
            await Banners.InsertOneAsync(Stored("a", 0));
            await ActiveIdsAsync("blocks-os");
            await Banners.InsertOneAsync(Stored("b", 1));

            NewService().ClearCache();

            (await ActiveIdsAsync("blocks-os")).Should().Equal("a", "b");
            _provider.Reads.Should().Be(2);
        }

        [Fact]
        public async Task A_save_delete_or_reorder_on_this_instance_is_seen_on_the_next_request()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId);
            var active = NewService();
            var admin = new PlatformBannerService(_fixture.DbContextProvider, Secret(_rootDatabaseName).Object, active, _clock);
            (await ActiveIdsAsync("blocks-os")).Should().BeEmpty();

            var request = Valid("now on");
            request.IsEnabled = true;
            var saved = await admin.SaveAsync(request);
            (await ActiveIdsAsync("blocks-os")).Should().Equal(saved.Banner!.Id);

            var second = Valid("second");
            second.IsEnabled = true;
            var secondId = (await admin.SaveAsync(second)).Banner!.Id;
            (await ActiveIdsAsync("blocks-os")).Should().Equal(secondId, saved.Banner.Id);

            await admin.ReorderAsync(new ReorderPlatformBannersRequest { Ids = [saved.Banner.Id, secondId] });
            (await ActiveIdsAsync("blocks-os")).Should().Equal(saved.Banner.Id, secondId);

            await admin.DeleteAsync(saved.Banner.Id);
            (await ActiveIdsAsync("blocks-os")).Should().Equal(secondId);
        }

        [Fact]
        public async Task A_failed_read_answers_an_empty_list_logs_one_warning_and_waits_30_seconds_before_reading_again()
        {
            _provider.Fail = true;

            for (var i = 0; i < 5; i++)
            {
                var response = await NewService().GetActiveAsync("blocks-os");
                response.Outcome.Should().Be(PlatformBannerOutcome.Ok);
                response.IsSuccess.Should().BeTrue();
                response.Banners.Should().BeEmpty();
            }

            _provider.Reads.Should().Be(1);
            var warning = _logger.Entries.Should().ContainSingle().Subject;
            warning.Level.Should().Be(LogLevel.Warning);
            warning.Message.Should().Be("Platform banners could not be read. ExceptionType=TimeoutException");
            warning.Exception.Should().BeNull("neither the exception's message nor its stack trace is logged");
            warning.Message.Should().NotContain("db.internal");

            _provider.Fail = false;
            await Banners.InsertOneAsync(Stored("back", 0));
            _clock.Advance(TimeSpan.FromSeconds(30));
            (await ActiveIdsAsync("blocks-os")).Should().Equal("back");
            _provider.Reads.Should().Be(2);
        }

        [Fact]
        public async Task A_read_that_fails_slowly_is_still_not_repeated_for_30_seconds_after_the_failure()
        {
            _provider.Fail = true;
            // Like an unreachable database: the driver gives up only after its 30-second server-selection timeout.
            _provider.BeforeFail = () => _clock.Advance(TimeSpan.FromSeconds(30));

            (await NewService().GetActiveAsync("blocks-os")).Banners.Should().BeEmpty();
            _clock.Advance(TimeSpan.FromSeconds(29));
            (await NewService().GetActiveAsync("blocks-os")).Banners.Should().BeEmpty();

            _provider.Reads.Should().Be(1);
        }

        [Fact]
        public async Task Clearing_the_cache_makes_the_next_request_read_the_database_again()
        {
            await Banners.InsertOneAsync(Stored("old", 0));
            var service = NewService();
            (await ActiveIdsAsync("blocks-os")).Should().Equal("old");

            await Banners.InsertOneAsync(Stored("new", 1));
            service.ClearCache();

            (await ActiveIdsAsync("blocks-os")).Should().Equal("old", "new");
            _provider.Reads.Should().Be(2);
        }

        [Fact]
        public async Task Concurrent_requests_after_expiry_share_one_read()
        {
            await Banners.InsertOneAsync(Stored("a", 0));

            await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => NewService().GetActiveAsync("blocks-os")));

            _provider.Reads.Should().Be(1);
        }
    }
}
