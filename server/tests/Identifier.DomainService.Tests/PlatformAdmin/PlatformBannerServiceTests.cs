using System.Text.Json;
using FluentAssertions;
using Identifier.DomainService.PlatformAdmin.Banners;
using MongoDB.Driver;
using Moq;
using static Identifier.DomainService.Tests.PlatformAdmin.PlatformAdminTestContext;
using static Identifier.DomainService.Tests.PlatformAdmin.PlatformBannerTestData;

namespace Identifier.DomainService.Tests.PlatformAdmin
{
    /// <summary>
    /// The platform admin's banner list against a real MongoDB: every stored rule and error key, the order (new banners
    /// on top, delete closes the gap, reorder), versions, the cap, and that the list never carries the details content.
    /// Each test works in a root database of its own.
    /// </summary>
    [Collection(MongoIntegrationCollection.Name)]
    public sealed class PlatformBannerServiceTests
    {
        private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

        private readonly MongoIntegrationFixture _fixture;
        private readonly string _rootDatabaseName = NewRootDatabaseName();
        private readonly TestClock _clock = new(Now);
        private readonly Mock<IActivePlatformBannerService> _active = new();

        public PlatformBannerServiceTests(MongoIntegrationFixture fixture)
        {
            _fixture = fixture;
        }

        private PlatformBannerService NewService() =>
            new(_fixture.DbContextProvider, Secret(_rootDatabaseName).Object, _active.Object, _clock);

        private IMongoCollection<PlatformBanner> Banners =>
            _fixture.DbContextProvider.GetDatabase("mongodb://localhost:27017", _rootDatabaseName)
                .GetCollection<PlatformBanner>(PlatformBannerService.CollectionName);

        private async Task<PlatformBanner> StoredAsync(string id) =>
            await Banners.Find(b => b.Id == id).SingleAsync();

        private async Task<string> CreateAsync(PlatformBannerService service, string name)
        {
            var response = await service.SaveAsync(Valid(name));
            response.Outcome.Should().Be(PlatformBannerOutcome.Ok, string.Join(", ", response.Errors?.Values ?? []));
            return response.Banner!.Id;
        }

        // ---- Create, update (H4, H5, E1) ----

        [Fact]
        public async Task A_new_banner_goes_to_the_top_and_the_others_move_down_with_unchanged_versions()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId);
            var service = NewService();
            var b1 = await CreateAsync(service, "b1");
            var b2 = await CreateAsync(service, "b2");

            _clock.Advance(TimeSpan.FromMinutes(5));
            var response = await service.SaveAsync(Valid());

            response.Outcome.Should().Be(PlatformBannerOutcome.Ok);
            response.IsSuccess.Should().BeTrue();
            var created = response.Banner!;
            created.Version.Should().Be(1);
            created.Order.Should().Be(0);
            created.Status.Should().Be("Off");
            created.AllApps.Should().BeTrue();
            created.StartsAt.Should().BeNull();
            created.EndsAt.Should().BeNull();

            var stored = await StoredAsync(created.Id);
            Guid.TryParse(stored.Id, out var _guid).Should().BeTrue();
            stored.CreatedBy.Should().Be("user-1");
            stored.LastUpdatedBy.Should().Be("user-1");
            stored.CreatedDate.Should().Be(_clock.Now.UtcDateTime);
            stored.LastUpdatedDate.Should().Be(_clock.Now.UtcDateTime);

            (await StoredAsync(b2)).Order.Should().Be(1);
            (await StoredAsync(b1)).Order.Should().Be(2);
            (await StoredAsync(b2)).Version.Should().Be(1);
            (await StoredAsync(b1)).Version.Should().Be(1);
            _active.Verify(a => a.ClearCache(), Times.Exactly(3));
        }

        [Fact]
        public async Task An_update_raises_the_version_keeps_the_order_and_sets_the_audit_fields()
        {
            string id;
            using (new PlatformAdminTestContext(RootTenantId))
            {
                var first = NewService();
                id = await CreateAsync(first, "a");
                await CreateAsync(first, "b");
            }

            var createdAt = (await StoredAsync(id)).CreatedDate;
            _clock.Advance(TimeSpan.FromHours(1));
            var update = Valid("a renamed");
            update.Id = id;
            update.Version = 1;
            update.IsEnabled = true;

            using var _ = new PlatformAdminTestContext(RootTenantId);
            BlocksContextUser("user-2");
            var response = await NewService().SaveAsync(update);

            response.Outcome.Should().Be(PlatformBannerOutcome.Ok);
            response.Banner!.Version.Should().Be(2);
            response.Banner.Order.Should().Be(1);
            response.Banner.Status.Should().Be("Live");
            var stored = await StoredAsync(id);
            stored.Name.Should().Be("a renamed");
            stored.Version.Should().Be(2);
            stored.Order.Should().Be(1);
            stored.CreatedDate.Should().Be(createdAt);
            stored.CreatedBy.Should().Be("user-1");
            stored.LastUpdatedDate.Should().Be(_clock.Now.UtcDateTime);
            stored.LastUpdatedBy.Should().Be("user-2");
        }

        private static void BlocksContextUser(string userId) =>
            Blocks.Genesis.BlocksContext.SetContext(Blocks.Genesis.BlocksContext.Create(
                tenantId: RootTenantId, roles: [], userId: userId, isAuthenticated: true,
                requestUri: "https://console.blocks.com/test", organizationId: "default", expireOn: DateTime.UtcNow.AddHours(1),
                email: "admin@blocks.com", permissions: [], userName: "admin@blocks.com", phoneNumber: "0000000000",
                displayName: "Test Admin", oauthToken: string.Empty, originalTenantId: RootTenantId, impersonated: true));

        [Theory]
        [InlineData(1)]
        [InlineData(720)]
        [InlineData(null)]
        public async Task The_reopen_hours_are_stored_and_can_be_changed(int? hours)
        {
            using var _ = new PlatformAdminTestContext(RootTenantId);
            var service = NewService();
            var create = Valid();
            create.ReopenAfterHours = 24;
            var created = (await service.SaveAsync(create)).Banner!;
            created.ReopenAfterHours.Should().Be(24);

            var update = Valid();
            update.Id = created.Id;
            update.Version = 1;
            update.ReopenAfterHours = hours;
            (await service.SaveAsync(update)).Banner!.ReopenAfterHours.Should().Be(hours);

            (await StoredAsync(created.Id)).ReopenAfterHours.Should().Be(hours);
            (await service.ListAsync()).Banners.Single().ReopenAfterHours.Should().Be(hours);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(721)]
        public async Task Reopen_hours_out_of_range_are_refused(int hours)
        {
            using var _ = new PlatformAdminTestContext(RootTenantId);
            var request = Valid();
            request.ReopenAfterHours = hours;

            var response = await NewService().SaveAsync(request);

            response.Outcome.Should().Be(PlatformBannerOutcome.Invalid);
            response.Errors.Should().ContainSingle().Which.Key.Should().Be("ReopenAfterHours");
        }

        [Fact]
        public async Task A_banner_that_is_not_closable_stores_no_reopen_hours()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId);
            var request = Valid();
            request.IsClosable = false;
            request.ReopenAfterHours = 24;

            (await NewService().SaveAsync(request)).Banner!.ReopenAfterHours.Should().BeNull();
        }

        [Fact]
        public async Task A_save_with_a_stale_version_is_a_conflict_and_changes_nothing()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId);
            var service = NewService();
            var id = await CreateAsync(service, "b1");
            var byA = Valid("A's change");
            byA.Id = id;
            byA.Version = 1;
            (await service.SaveAsync(byA)).Outcome.Should().Be(PlatformBannerOutcome.Ok);

            var byB = Valid("B's change");
            byB.Id = id;
            byB.Version = 1;
            var response = await service.SaveAsync(byB);

            response.Outcome.Should().Be(PlatformBannerOutcome.Conflict);
            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("Version").WhoseValue.Should().Be("The banner was changed by someone else.");
            var stored = await StoredAsync(id);
            stored.Name.Should().Be("A's change");
            stored.Version.Should().Be(2);
        }

        [Fact]
        public async Task An_unknown_id_is_not_found_for_get_update_and_delete()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId);
            var service = NewService();
            var unknown = Guid.NewGuid().ToString();
            var update = Valid();
            update.Id = unknown;
            update.Version = 1;

            foreach (var response in new PlatformBannerCommandResponse[]
            {
                await service.GetAsync(unknown),
                await service.GetAsync(null),
                await service.SaveAsync(update),
                await service.DeleteAsync(unknown),
                await service.DeleteAsync(" "),
            })
            {
                response.Outcome.Should().Be(PlatformBannerOutcome.NotFound);
                response.Errors.Should().ContainKey("Id").WhoseValue.Should().Be("Banner not found.");
            }

            (await Banners.CountDocumentsAsync(FilterDefinition<PlatformBanner>.Empty)).Should().Be(0);
        }

        // ---- Validation (C4, C12, C16, E3) ----

        [Fact]
        public async Task A_save_breaking_several_rules_reports_each_field_and_stores_nothing()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId);
            var request = Valid();
            request.Message = new string('m', 281);
            request.AllApps = false;
            request.Apps = [];
            request.StartsAt = new DateTime(2027, 1, 10, 10, 0, 0, DateTimeKind.Utc);
            request.EndsAt = new DateTime(2027, 1, 10, 9, 0, 0, DateTimeKind.Utc);
            request.Details = new PlatformBannerDetailsRequest { Title = "", Content = "x" };

            var response = await NewService().SaveAsync(request);

            response.Outcome.Should().Be(PlatformBannerOutcome.Invalid);
            response.IsSuccess.Should().BeFalse();
            response.Errors!.Keys.Should().BeEquivalentTo("Message", "Apps", "EndsAt", "Details.Title");
            (await Banners.CountDocumentsAsync(FilterDefinition<PlatformBanner>.Empty)).Should().Be(0);
            _active.Verify(a => a.ClearCache(), Times.Never);
        }

        public static TheoryData<string, string> BrokenRules() => new()
        {
            { "name-empty", "Name" },
            { "name-blank", "Name" },
            { "name-81", "Name" },
            { "message-empty", "Message" },
            { "message-281", "Message" },
            { "message-lf", "Message" },
            { "message-cr", "Message" },
            { "message-trailing-lf", "Message" },
            { "message-line-separator", "Message" },
            { "message-next-line", "Message" },
            { "type-unknown", "Type" },
            { "type-missing", "Type" },
            { "type-lowercase", "Type" },
            { "apps-null", "Apps" },
            { "apps-unknown", "Apps" },
            { "apps-duplicate", "Apps" },
            { "apps-seven", "Apps" },
            { "ends-equal-starts", "EndsAt" },
            { "link-25", "Details.LinkText" },
            { "title-blank", "Details.Title" },
            { "title-101", "Details.Title" },
            { "content-5001", "Details.Content" },
            { "update-without-version", "Version" },
        };

        private static void Break(SavePlatformBannerRequest r, string rule)
        {
            var details = new PlatformBannerDetailsRequest { LinkText = "Learn more", Title = "Title", Content = "Body" };
            switch (rule)
            {
                case "name-empty": r.Name = null; break;
                case "name-blank": r.Name = "   "; break;
                case "name-81": r.Name = new string('n', 81); break;
                case "message-empty": r.Message = " "; break;
                case "message-281": r.Message = new string('m', 281); break;
                case "message-lf": r.Message = "one\ntwo"; break;
                case "message-cr": r.Message = "one\rtwo"; break;
                case "message-trailing-lf": r.Message = "one line\n"; break;
                case "message-line-separator": r.Message = "one\u2028two"; break;
                case "message-next-line": r.Message = "one\u0085two"; break;
                case "type-unknown": r.Type = "Danger"; break;
                case "type-missing": r.Type = null; break;
                case "type-lowercase": r.Type = "info"; break;
                case "apps-null": r.AllApps = false; r.Apps = null; break;
                case "apps-unknown": r.AllApps = false; r.Apps = ["blocks-iam", "blocks-data"]; break;
                case "apps-duplicate": r.AllApps = false; r.Apps = ["blocks-iam", "blocks-iam"]; break;
                case "apps-seven": r.AllApps = false; r.Apps = [.. PlatformBannerApps.All, "blocks-os"]; break;
                case "ends-equal-starts": r.StartsAt = r.EndsAt = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc); break;
                case "link-25": details.LinkText = new string('l', 25); r.Details = details; break;
                case "title-blank": details.Title = "  "; r.Details = details; break;
                case "title-101": details.Title = new string('t', 101); r.Details = details; break;
                case "content-5001": details.Content = new string('c', 5001); r.Details = details; break;
                case "update-without-version": r.Id = Guid.NewGuid().ToString(); r.Version = null; break;
                default: throw new ArgumentOutOfRangeException(nameof(rule), rule, null);
            }
        }

        [Theory]
        [MemberData(nameof(BrokenRules))]
        public async Task Each_broken_rule_is_reported_under_its_field_and_nothing_is_stored(string rule, string field)
        {
            using var _ = new PlatformAdminTestContext(RootTenantId);
            var request = Valid();
            Break(request, rule);

            var response = await NewService().SaveAsync(request);

            response.Outcome.Should().Be(PlatformBannerOutcome.Invalid);
            response.Errors!.Keys.Should().Equal(field);
            response.Errors[field].Should().NotBeNullOrWhiteSpace();
            (await Banners.CountDocumentsAsync(FilterDefinition<PlatformBanner>.Empty)).Should().Be(0);
        }

        [Fact]
        public async Task Values_at_the_limits_are_stored_trimmed_and_the_content_as_written()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId);
            var request = Valid();
            request.Name = "  " + new string('n', 80) + "  ";
            request.Message = " " + new string('m', 280) + " ";
            request.Type = "Critical";
            request.AllApps = false;
            request.Apps = ["blocks-studio", "blocks-os"];
            request.StartsAt = new DateTime(2027, 1, 10, 3, 0, 0, DateTimeKind.Utc);
            request.EndsAt = new DateTime(2027, 1, 10, 3, 1, 0, DateTimeKind.Utc);
            var content = "  ## Heading\n\n" + new string('c', 4986);
            content.Length.Should().Be(5000);
            request.Details = new PlatformBannerDetailsRequest
            {
                LinkText = " " + new string('l', 24) + " ",
                Title = " " + new string('t', 100) + " ",
                Content = content,
                AutoOpen = true,
            };

            var response = await NewService().SaveAsync(request);

            response.Outcome.Should().Be(PlatformBannerOutcome.Ok);
            var stored = await StoredAsync(response.Banner!.Id);
            stored.Name.Should().Be(new string('n', 80));
            stored.Message.Should().Be(new string('m', 280));
            stored.Type.Should().Be(PlatformBannerType.Critical);
            stored.AllApps.Should().BeFalse();
            stored.Apps.Should().Equal("blocks-studio", "blocks-os");
            stored.StartsAt.Should().Be(new DateTime(2027, 1, 10, 3, 0, 0, DateTimeKind.Utc));
            stored.Details!.LinkText.Should().Be(new string('l', 24));
            stored.Details.Title.Should().Be(new string('t', 100));
            stored.Details.Content.Should().Be(content, "the content is Markdown, stored exactly as written");
            stored.Details.AutoOpen.Should().BeTrue();
        }

        [Fact]
        public async Task All_apps_stores_no_app_list_and_no_details_stores_null()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId);
            var request = Valid();
            request.AllApps = true;
            request.Apps = ["blocks-iam", "nonsense"];
            request.Details = null;

            var response = await NewService().SaveAsync(request);

            response.Outcome.Should().Be(PlatformBannerOutcome.Ok);
            var stored = await StoredAsync(response.Banner!.Id);
            stored.Apps.Should().BeEmpty();
            stored.Details.Should().BeNull();
            response.Banner.Details.Should().BeNull();
        }

        [Fact]
        public async Task Html_in_the_texts_is_stored_as_typed()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId);
            var request = Valid("<b>Name</b>");
            request.Message = "<script>alert(1)</script>";
            request.Details = new PlatformBannerDetailsRequest { LinkText = "<i>go</i>", Title = "<h1>T</h1>", Content = "<b>Hi</b>" };

            var response = await NewService().SaveAsync(request);

            var stored = await StoredAsync(response.Banner!.Id);
            stored.Name.Should().Be("<b>Name</b>");
            stored.Message.Should().Be("<script>alert(1)</script>");
            stored.Details!.Title.Should().Be("<h1>T</h1>");
            stored.Details.Content.Should().Be("<b>Hi</b>");
        }

        [Fact]
        public async Task Dates_without_a_zone_are_taken_as_utc_and_local_ones_are_converted()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId);
            var request = Valid();
            request.StartsAt = new DateTime(2027, 1, 10, 3, 0, 0, DateTimeKind.Unspecified);
            var localEnd = new DateTime(2027, 1, 11, 3, 0, 0, DateTimeKind.Local);
            request.EndsAt = localEnd;

            var response = await NewService().SaveAsync(request);

            var stored = await StoredAsync(response.Banner!.Id);
            stored.StartsAt.Should().Be(new DateTime(2027, 1, 10, 3, 0, 0, DateTimeKind.Utc));
            stored.EndsAt.Should().Be(localEnd.ToUniversalTime());
        }

        // ---- Cap (C5, E11) ----

        [Fact]
        public async Task A_new_banner_is_refused_when_100_exist_but_an_update_still_works()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId);
            await Banners.InsertManyAsync(Enumerable.Range(0, 100).Select(i => Stored("seed-" + i, i, enabled: false)));

            var response = await NewService().SaveAsync(Valid());

            response.Outcome.Should().Be(PlatformBannerOutcome.Invalid);
            response.Errors.Should().ContainKey("Banners").WhoseValue.Should().Be("There are already 100 banners, the most allowed.");
            (await Banners.CountDocumentsAsync(FilterDefinition<PlatformBanner>.Empty)).Should().Be(100);

            var update = Valid("seed renamed");
            update.Id = "seed-5";
            update.Version = 1;
            (await NewService().SaveAsync(update)).Outcome.Should().Be(PlatformBannerOutcome.Ok);
        }

        // ---- Delete (H11), reorder (H9, C8, E5) ----

        [Fact]
        public async Task Delete_removes_the_banner_and_closes_the_gap()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId);
            await Banners.InsertManyAsync([Stored("a", 0), Stored("b", 1), Stored("c", 2)]);

            var response = await NewService().DeleteAsync("b");

            response.Outcome.Should().Be(PlatformBannerOutcome.Ok);
            response.IsSuccess.Should().BeTrue();
            (await NewService().GetAsync("b")).Outcome.Should().Be(PlatformBannerOutcome.NotFound);
            (await StoredAsync("a")).Order.Should().Be(0);
            (await StoredAsync("c")).Order.Should().Be(1);
            _active.Verify(a => a.ClearCache(), Times.Once);
        }

        [Fact]
        public async Task Reorder_sets_each_order_to_its_position_and_keeps_every_version()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId);
            var c = Stored("c", 2);
            c.Version = 7;
            await Banners.InsertManyAsync([Stored("a", 0), Stored("b", 1), c]);

            var response = await NewService().ReorderAsync(new ReorderPlatformBannersRequest { Ids = ["c", "a", "b"] });

            response.Outcome.Should().Be(PlatformBannerOutcome.Ok);
            (await StoredAsync("c")).Order.Should().Be(0);
            (await StoredAsync("a")).Order.Should().Be(1);
            (await StoredAsync("b")).Order.Should().Be(2);
            (await StoredAsync("c")).Version.Should().Be(7);
            (await StoredAsync("a")).Version.Should().Be(1);
            var list = await NewService().ListAsync();
            list.Banners.Select(b => b.Id).Should().Equal("c", "a", "b");
            _active.Verify(a => a.ClearCache(), Times.Once);
        }

        public static TheoryData<string[]?> MismatchedIds() => new()
        {
            new[] { "c", "a" },
            new[] { "c", "a", "b", "x" },
            new[] { "c", "a", "x" },
            new[] { "c", "a", "a" },
            new[] { "c", "a", "b", "b" },
            Array.Empty<string>(),
            null,
        };

        [Theory]
        [MemberData(nameof(MismatchedIds))]
        public async Task Reorder_without_exactly_the_current_ids_is_a_conflict_and_changes_nothing(string[]? ids)
        {
            using var _ = new PlatformAdminTestContext(RootTenantId);
            await Banners.InsertManyAsync([Stored("a", 0), Stored("b", 1), Stored("c", 2)]);

            var response = await NewService().ReorderAsync(new ReorderPlatformBannersRequest { Ids = ids?.ToList() });

            response.Outcome.Should().Be(PlatformBannerOutcome.Conflict);
            response.Errors.Should().ContainKey("Ids").WhoseValue.Should().Be("The list of banners has changed.");
            (await StoredAsync("a")).Order.Should().Be(0);
            (await StoredAsync("b")).Order.Should().Be(1);
            (await StoredAsync("c")).Order.Should().Be(2);
            _active.Verify(a => a.ClearCache(), Times.Never);
        }

        [Fact]
        public async Task A_write_repairs_gaps_and_duplicates_left_by_writers_on_other_instances()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId);
            var older = Stored("older", 2);
            var newer = Stored("newer", 2);
            newer.CreatedDate = older.CreatedDate.AddMinutes(1);
            await Banners.InsertManyAsync([Stored("first", 0), older, newer, Stored("last", 9)]);

            (await NewService().DeleteAsync("first")).Outcome.Should().Be(PlatformBannerOutcome.Ok);

            var list = await NewService().ListAsync();
            list.Banners.Select(b => b.Id).Should().Equal("newer", "older", "last");
            list.Banners.Select(b => b.Order).Should().Equal(0, 1, 2);
        }

        // ---- List and Get (H1, C15) ----

        [Fact]
        public async Task List_computes_each_status_from_the_server_clock()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId);
            var now = Now.UtcDateTime;
            await Banners.InsertManyAsync(
            [
                Stored("off", 0, enabled: false),
                Stored("ended", 1, endsAt: now.AddMinutes(-1)),
                Stored("ends-now", 2, endsAt: now),
                Stored("scheduled", 3, startsAt: now.AddMinutes(1)),
                Stored("starts-now", 4, startsAt: now, endsAt: now.AddMinutes(1)),
                Stored("live", 5),
            ]);

            var list = await NewService().ListAsync();

            list.IsSuccess.Should().BeTrue();
            list.TotalCount.Should().Be(6);
            list.Banners.Select(b => (b.Id, b.Status)).Should().Equal(
                ("off", "Off"), ("ended", "Ended"), ("ends-now", "Ended"), ("scheduled", "Scheduled"), ("starts-now", "Live"), ("live", "Live"));
        }

        [Fact]
        public async Task An_empty_list_is_a_success_with_no_banners()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId);

            var list = await NewService().ListAsync();

            list.IsSuccess.Should().BeTrue();
            list.TotalCount.Should().Be(0);
            list.Banners.Should().BeEmpty();
        }

        [Fact]
        public async Task The_list_carries_no_details_text_but_get_carries_every_field()
        {
            using var _ = new PlatformAdminTestContext(RootTenantId);
            var details = new PlatformBannerDetails { LinkText = "Read it", Title = "Secret-ish title", Content = "Long **content**", AutoOpen = true };
            await Banners.InsertOneAsync(Stored("d", 0, allApps: false, apps: ["blocks-iam"], details: details));

            var list = await NewService().ListAsync();
            var item = list.Banners.Single();
            item.HasDetails.Should().BeTrue();
            item.AutoOpen.Should().BeTrue();
            item.Apps.Should().Equal("blocks-iam");
            item.Type.Should().Be("Info");
            var listJson = JsonSerializer.Serialize(list, WebJson);
            listJson.Should().NotContain("Secret-ish title").And.NotContain("content").And.NotContain("Read it");
            listJson.Should().NotContain("createdBy").And.NotContain("lastUpdatedBy");

            var get = await NewService().GetAsync("d");
            get.Outcome.Should().Be(PlatformBannerOutcome.Ok);
            get.Banner!.Details.Should().BeEquivalentTo(new { LinkText = "Read it", Title = "Secret-ish title", Content = "Long **content**", AutoOpen = true });
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(get, WebJson));
            var banner = doc.RootElement.GetProperty("banner");
            banner.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
                "id", "name", "message", "type", "isClosable", "reopenAfterHours", "allApps", "apps", "startsAt", "endsAt", "isEnabled", "details",
                "order", "version", "status", "createdDate", "lastUpdatedDate");
        }
    }
}
