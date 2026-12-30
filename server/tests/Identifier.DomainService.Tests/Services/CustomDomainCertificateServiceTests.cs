using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Security;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Blocks.Genesis;
using FluentAssertions;
using Identifier.DomainService.Shared;
using Identifier.DomainService.Shared.Certificates;
using Identifier.DomainService.Shared.Entities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using StackExchange.Redis;

namespace Identifier.DomainService.Tests.Services
{
    /// <summary>
    /// Spec #340 §6: which hosts are checked, the state rules, the warning window, the limits, the cache
    /// and the once-a-minute re-check, with a fake probe, an in-memory cache and a hand-driven clock.
    /// </summary>
    public class CustomDomainCertificateServiceTests
    {
        private const string TenantId = "t1";
        private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

        private readonly Mock<ITenants> _tenants = new();
        private readonly FakeCache _cache = new();
        private readonly FakeProbe _probe = new();
        private readonly ManualTimeProvider _time = new(new DateTimeOffset(Now));
        private readonly ListLogger _logger = new();
        private readonly Dictionary<string, string?> _settings = new() { ["CnameRecordDomain"] = "blocksapi" };

        private CustomDomainCertificateService Service() => new(
            _logger,
            _tenants.Object,
            new ConfigurationBuilder().AddInMemoryCollection(_settings).Build(),
            _cache.Client,
            _probe,
            _time);

        private void GivenApplications(params Applications[] applications) =>
            _tenants.Setup(t => t.GetTenantByID(TenantId)).Returns(new Tenant
            {
                DbConnectionString = "mongodb://x",
                JwtTokenParameters = new JwtTokenParameters { IssueDate = Now, PrivateCertificatePassword = "pwd" },
                TenantId = TenantId,
                Applications = applications.ToList(),
            });

        private static Applications Verified(string domain, string cookieDomain, DomainType type = DomainType.Custom) => new()
        {
            Domain = domain,
            CookieDomain = cookieDomain,
            IsDomainVerified = true,
            DomainType = type,
        };

        private static TlsProbeResult Facts(DateTime notAfter, SslPolicyErrors errors = SslPolicyErrors.None, DateTime? notBefore = null, params string[] names) => new()
        {
            NotBefore = notBefore ?? notAfter.AddDays(-90),
            NotAfter = notAfter,
            Issuer = "Let's Encrypt",
            DnsNames = names.ToList(),
            PolicyErrors = errors,
        };

        // ─── Host selection (H2, C1) ──────────────────────────────────────────────

        [Fact]
        public async Task GetAsync_NoTenant_ReturnsProjectNotFound()
        {
            using var _ = new BlocksTestContext(tenantId: TenantId);
            _tenants.Setup(t => t.GetTenantByID(It.IsAny<string>())).Returns((Tenant?)null);

            var response = await Service().GetAsync(CancellationToken.None);

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainKey("project_not_found").WhoseValue.Should().Be("The project could not be found.");
            _probe.Calls.Should().BeEmpty();
        }

        [Fact]
        public async Task GetAsync_ChecksOnlyVerifiedCustomDomains_InProjectOrder_WithTheSetupGuideApiHost()
        {
            using var _ = new BlocksTestContext(tenantId: TenantId);
            GivenApplications(
                Verified("https://app.townsquare11.com", "townsquare11.com"),
                new Applications { Domain = "https://beta.townsquare11.com", CookieDomain = "townsquare11.com", IsDomainVerified = false, DomainType = DomainType.Custom },
                Verified("https://selise-club.slsblx.com", "slsblx.com", DomainType.PlatformSubdomain),
                // Unspecified resolves the way the setup guide resolves it.
                Verified("https://other.slsblx.com", "slsblx.com", DomainType.Unspecified),
                Verified("https://shop.clubmart.io/", "", DomainType.Unspecified),
                Verified("https://bad_host!.example.com", "example.com"));

            var response = await Service().GetAsync(CancellationToken.None);

            response.IsSuccess.Should().BeTrue();
            response.Domains.Select(d => d.Domain).Should().Equal("https://app.townsquare11.com", "https://shop.clubmart.io/");
            response.Domains[0].DomainCertificate.Host.Should().Be("app.townsquare11.com");
            response.Domains[0].ApiCertificate.Host.Should().Be("blocksapi.townsquare11.com");
            response.Domains[1].DomainCertificate.Host.Should().Be("shop.clubmart.io");
            response.Domains[1].ApiCertificate.Host.Should().Be("blocksapi.clubmart.io");
            _probe.Calls.Should().BeEquivalentTo("app.townsquare11.com", "blocksapi.townsquare11.com", "shop.clubmart.io", "blocksapi.clubmart.io");
            _logger.Warnings.Should().ContainSingle(w => w.Contains("bad_host!.example.com"));
        }

        [Fact]
        public async Task GetAsync_NoCheckableDomain_ReturnsEmptyList()
        {
            using var _ = new BlocksTestContext(tenantId: TenantId);
            GivenApplications(Verified("https://selise-club.slsblx.com", "slsblx.com", DomainType.PlatformSubdomain));

            var response = await Service().GetAsync(CancellationToken.None);

            response.IsSuccess.Should().BeTrue();
            response.Domains.Should().BeEmpty();
            _probe.Calls.Should().BeEmpty();
        }

        [Fact]
        public async Task GetAsync_ReadsOnlyTheCallersProject()
        {
            using var _ = new BlocksTestContext(tenantId: TenantId);
            GivenApplications(Verified("https://app.townsquare11.com", "townsquare11.com"));

            await Service().GetAsync(CancellationToken.None);

            _tenants.Verify(t => t.GetTenantByID(TenantId), Times.Once);
            _tenants.Verify(t => t.GetTenantByID(It.Is<string>(id => id != TenantId)), Times.Never);
        }

        // ─── State rules (E1–E3, E6, C9) ─────────────────────────────────────────

        [Fact]
        public async Task GetAsync_E1_DomainExpiringApiValid_ItemExpiring()
        {
            using var _ = new BlocksTestContext(tenantId: TenantId);
            GivenApplications(Verified("https://app.townsquare11.com", "townsquare11.com"));
            _probe.Answer("app.townsquare11.com", Facts(new DateTime(2026, 12, 14, 6, 40, 0, DateTimeKind.Utc)));
            _probe.Answer("blocksapi.townsquare11.com", Facts(new DateTime(2027, 2, 21, 3, 12, 0, DateTimeKind.Utc)));

            var response = await Service().GetAsync(CancellationToken.None);

            response.WarningDays.Should().Be(5);
            var item = response.Domains.Single();
            item.State.Should().Be("expiring");
            item.DomainCertificate.State.Should().Be("expiring");
            item.DomainCertificate.DaysRemaining.Should().Be(4);
            item.DomainCertificate.ExpiresAt.Should().Be(new DateTime(2026, 12, 14, 6, 40, 0, DateTimeKind.Utc));
            item.DomainCertificate.Issuer.Should().Be("Let's Encrypt");
            item.DomainCertificate.Problem.Should().BeNull();
            item.DomainCertificate.ServedFor.Should().BeNull();
            item.DomainCertificate.CheckedAt.Should().Be(Now);
            item.ApiCertificate.State.Should().Be("valid");
            item.ApiCertificate.DaysRemaining.Should().Be(73);
        }

        [Theory]
        [InlineData(15, 5, "expiring")]
        [InlineData(16, 6, "valid")]
        public void Evaluate_E2_WindowEdge(int day, int days, string state)
        {
            var status = CustomDomainCertificateService.Evaluate("a.example.com", Facts(new DateTime(2026, 12, day, 0, 30, 0, DateTimeKind.Utc)), Now, 5);

            status.DaysRemaining.Should().Be(days);
            status.State.Should().Be(state);
        }

        [Fact]
        public void Evaluate_E3_ExpiredEarlierToday()
        {
            var status = CustomDomainCertificateService.Evaluate("a.example.com", Facts(new DateTime(2026, 12, 10, 6, 40, 0, DateTimeKind.Utc)), Now, 5);

            status.State.Should().Be("expired");
            status.DaysRemaining.Should().Be(0);
            status.Problem.Should().BeNull();
            status.ExpiresAt.Should().NotBeNull();
        }

        [Fact]
        public void Evaluate_E6_NameMismatch_ListsServedNames_AtMostFive()
        {
            var names = new[] { "*.slsblx.com", "a.x", "b.x", "c.x", "d.x", "e.x", "f.x" };
            var status = CustomDomainCertificateService.Evaluate("store.townsquare11.com",
                Facts(Now.AddDays(60), SslPolicyErrors.RemoteCertificateNameMismatch, null, names), Now, 5);

            status.State.Should().Be("invalid");
            status.Problem.Should().Be("name_mismatch");
            status.ServedFor.Should().Equal(names.Take(5));
        }

        [Theory]
        // Expired comes first, then not yet valid, then the name, then the chain.
        [InlineData(-1, -100, SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors, "expired", null)]
        [InlineData(60, 1, SslPolicyErrors.RemoteCertificateNameMismatch, "invalid", "not_yet_valid")]
        [InlineData(60, -30, SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors, "invalid", "name_mismatch")]
        [InlineData(60, -30, SslPolicyErrors.RemoteCertificateChainErrors, "invalid", "untrusted")]
        [InlineData(2, -30, SslPolicyErrors.RemoteCertificateChainErrors, "invalid", "untrusted")]
        public void Evaluate_C9_Order(int notAfterDays, int notBeforeDays, SslPolicyErrors errors, string state, string? problem)
        {
            var status = CustomDomainCertificateService.Evaluate("a.example.com",
                Facts(Now.AddDays(notAfterDays), errors, Now.AddDays(notBeforeDays), "other.example.com"), Now, 5);

            status.State.Should().Be(state);
            status.Problem.Should().Be(problem);
            if (problem == "name_mismatch") status.ServedFor.Should().Equal("other.example.com");
            else status.ServedFor.Should().BeNull(because: "served names are only reported for a name mismatch");
        }

        [Fact]
        public void Evaluate_ProbeFailure_IsUnknownWithoutFacts()
        {
            var status = CustomDomainCertificateService.Evaluate("a.example.com", TlsProbeResult.Failure("refused"), Now, 5);

            status.State.Should().Be("unknown");
            status.Problem.Should().Be("refused");
            status.ExpiresAt.Should().BeNull();
            status.DaysRemaining.Should().BeNull();
            status.Issuer.Should().BeNull();
        }

        [Theory]
        [InlineData("valid", "valid", "valid")]
        [InlineData("valid", "unknown", "unknown")]
        [InlineData("unknown", "expiring", "expiring")]
        [InlineData("expiring", "expired", "expired")]
        [InlineData("invalid", "expired", "invalid")]
        [InlineData("expired", "invalid", "expired")]
        [InlineData("expiring", "expiring", "expiring")]
        public void WorseState_RanksAndPrefersTheDomainCertificateOnATie(string domain, string api, string expected) =>
            CustomDomainCertificateService.WorseState(domain, api).Should().Be(expected);

        // ─── Warning window (E4, H4, C4) ─────────────────────────────────────────

        [Theory]
        [InlineData(null, 5, 0)]
        [InlineData("", 5, 1)]
        [InlineData("   ", 5, 1)]
        [InlineData("abc", 5, 1)]
        [InlineData("5.5", 5, 1)]
        [InlineData("0", 5, 1)]
        [InlineData("-3", 5, 1)]
        [InlineData("10", 10, 0)]
        [InlineData("120", 120, 0)]
        public async Task WarningDays_E4(string? configured, int expected, int warnings)
        {
            using var _ = new BlocksTestContext(tenantId: TenantId);
            _settings[CustomDomainCertificateService.WarningDaysSetting] = configured;
            GivenApplications();

            var service = Service();
            (await service.GetAsync(CancellationToken.None)).WarningDays.Should().Be(expected);
            (await service.GetAsync(CancellationToken.None)).WarningDays.Should().Be(expected);

            // Once per instance (the singleton, so once per Api start), not per request.
            _logger.Warnings.Count(w => w.Contains(CustomDomainCertificateService.WarningDaysSetting)).Should().Be(warnings);
        }

        [Fact]
        public async Task WarningDays_120_MakesACertificate100DaysOutExpiring()
        {
            using var _ = new BlocksTestContext(tenantId: TenantId);
            _settings[CustomDomainCertificateService.WarningDaysSetting] = "120";
            GivenApplications(Verified("https://app.townsquare11.com", "townsquare11.com"));
            _probe.AnswerAll(Facts(Now.AddDays(100), SslPolicyErrors.None, Now.AddDays(-30)));

            var item = (await Service().GetAsync(CancellationToken.None)).Domains.Single();

            item.DomainCertificate.State.Should().Be("expiring");
            item.ApiCertificate.State.Should().Be("expiring");
        }

        // ─── Shared API host (E8, H9) ────────────────────────────────────────────

        [Fact]
        public async Task GetAsync_E8_SharedApiHost_CheckedOnce_SameResultInBothItems()
        {
            using var _ = new BlocksTestContext(tenantId: TenantId);
            GivenApplications(
                Verified("https://app.selise.club", "selise.club"),
                Verified("https://portal.selise.club", "selise.club"));
            _probe.AnswerAll(Facts(Now.AddDays(60)));
            _probe.Answer("blocksapi.selise.club", Facts(Now.AddDays(3)));

            var response = await Service().GetAsync(CancellationToken.None);

            _probe.Calls.Count(h => h == "blocksapi.selise.club").Should().Be(1);
            _probe.Calls.Should().HaveCount(3);
            response.Domains.Should().HaveCount(2);
            response.Domains.Should().AllSatisfy(d =>
            {
                d.ApiCertificate.Host.Should().Be("blocksapi.selise.club");
                d.ApiCertificate.State.Should().Be("expiring");
                d.State.Should().Be("expiring");
            });
        }

        // ─── Cache (H10, C5, §6.5) ────────────────────────────────────────────────

        [Fact]
        public async Task GetAsync_H10_CacheHit_NoConnection_KeepsCheckedAt()
        {
            using var _ = new BlocksTestContext(tenantId: TenantId);
            GivenApplications(Verified("https://app.townsquare11.com", "townsquare11.com"));
            var checkedAt = Now.AddMinutes(-12);
            _cache.Put("domain-certificates::host::app.townsquare11.com", Cached(Facts(Now.AddDays(4)), checkedAt));
            _cache.Put("domain-certificates::host::blocksapi.townsquare11.com", Cached(TlsProbeResult.Failure("timeout"), checkedAt));

            var item = (await Service().GetAsync(CancellationToken.None)).Domains.Single();

            _probe.Calls.Should().BeEmpty();
            _cache.Writes.Should().BeEmpty();
            item.DomainCertificate.CheckedAt.Should().Be(checkedAt);
            item.DomainCertificate.State.Should().Be("expiring");
            item.ApiCertificate.State.Should().Be("unknown");
            item.ApiCertificate.Problem.Should().Be("timeout");
        }

        [Fact]
        public async Task GetAsync_WritesFactsForAnHour_AndFailuresForFiveMinutes()
        {
            using var _ = new BlocksTestContext(tenantId: TenantId);
            GivenApplications(Verified("https://clubmart.io", ""));
            _probe.Answer("clubmart.io", Facts(Now.AddDays(40)));
            _probe.Answer("blocksapi.clubmart.io", TlsProbeResult.Failure("not_public"));

            var item = (await Service().GetAsync(CancellationToken.None)).Domains.Single();

            item.ApiCertificate.State.Should().Be("unknown");
            item.ApiCertificate.Problem.Should().Be("not_public");
            _cache.Writes.Should().BeEquivalentTo(new[]
            {
                ("domain-certificates::host::clubmart.io", 3600L),
                ("domain-certificates::host::blocksapi.clubmart.io", 300L),
            });
            var stored = JsonSerializer.Deserialize<TlsProbeResult>(_cache.Get("domain-certificates::host::clubmart.io")!, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            stored.CheckedAt.Should().Be(Now);
            stored.Issuer.Should().Be("Let's Encrypt");
        }

        [Theory]
        [InlineData("{not json")]
        [InlineData("{}")]
        [InlineData("null")]
        public async Task GetAsync_UnreadableCacheEntry_IsAMiss_AndIsOverwritten(string stored)
        {
            using var _ = new BlocksTestContext(tenantId: TenantId);
            GivenApplications(Verified("https://app.townsquare11.com", "townsquare11.com"));
            _cache.Put("domain-certificates::host::app.townsquare11.com", stored);
            _cache.Put("domain-certificates::host::blocksapi.townsquare11.com", Cached(Facts(Now.AddDays(60)), Now.AddMinutes(-1)));
            _probe.AnswerAll(Facts(Now.AddDays(30)));

            var item = (await Service().GetAsync(CancellationToken.None)).Domains.Single();

            _probe.Calls.Should().Equal("app.townsquare11.com");
            item.DomainCertificate.State.Should().Be("valid");
            _cache.Get("domain-certificates::host::app.townsquare11.com").Should().Contain("\"notAfter\":\"2027-01-09T12:00:00Z\"");
        }

        // ─── Limits (C5–C7, E11) ──────────────────────────────────────────────────

        [Fact]
        public async Task GetAsync_E11_EightAtOnce_FiveSecondsEach_TenSecondDeadline_CutOffsNotCached()
        {
            using var _ = new BlocksTestContext(tenantId: TenantId);
            // 6 checkable domains with their own API hosts: 12 hosts, each answering after 6 s.
            GivenApplications(Enumerable.Range(1, 6).Select(i => Verified($"https://app.site{i}.com", $"site{i}.com")).ToArray());
            _probe.Slow(TimeSpan.FromSeconds(6), _time);

            var pending = Service().GetAsync(CancellationToken.None);

            await _probe.WaitForStartedAsync(8);
            _probe.MaxConcurrent.Should().Be(8);
            _probe.Started.Should().Be(8);

            // The other 4 start only when the first 8 are cut at 5 s.
            _time.Advance(TimeSpan.FromSeconds(4.9));
            await Task.Delay(50);
            _probe.Started.Should().Be(8);

            _time.Advance(TimeSpan.FromSeconds(0.1));
            await _probe.WaitForStartedAsync(12);
            _probe.Started.Should().Be(12);
            _cache.Writes.Should().BeEmpty(because: "the results are written once the request has all of them");
            pending.IsCompleted.Should().BeFalse();

            _time.Advance(TimeSpan.FromSeconds(5));
            var response = await pending.WaitAsync(TimeSpan.FromSeconds(10));

            response.IsSuccess.Should().BeTrue();
            response.Domains.SelectMany(d => new[] { d.DomainCertificate, d.ApiCertificate })
                .Should().AllSatisfy(c =>
                {
                    c.State.Should().Be("unknown");
                    c.Problem.Should().Be("timeout");
                });
            // The 8 cut by their own 5 s are cached for 5 minutes; the 4 the deadline stopped are not.
            _cache.Writes.Should().HaveCount(8).And.OnlyContain(w => w.Ttl == 300);
        }

        [Fact]
        public async Task GetAsync_C5_OneSlowHost_TimesOutAlone()
        {
            using var _ = new BlocksTestContext(tenantId: TenantId);
            GivenApplications(Verified("https://app.townsquare11.com", "townsquare11.com"));
            _probe.Answer("app.townsquare11.com", Facts(Now.AddDays(60)));
            _probe.Slow(TimeSpan.FromSeconds(30), _time, "blocksapi.townsquare11.com");

            var pending = Service().GetAsync(CancellationToken.None);
            await _probe.WaitForStartedAsync(2);
            _time.Advance(TimeSpan.FromSeconds(5));
            var item = (await pending.WaitAsync(TimeSpan.FromSeconds(10))).Domains.Single();

            item.DomainCertificate.State.Should().Be("valid");
            item.ApiCertificate.Problem.Should().Be("timeout");
            item.State.Should().Be("unknown");
            _cache.Writes.Should().Contain(("domain-certificates::host::blocksapi.townsquare11.com", 300L));
        }

        [Fact]
        public async Task GetAsync_ClientAbort_CancelsAndReturnsNothing()
        {
            using var _ = new BlocksTestContext(tenantId: TenantId);
            GivenApplications(Verified("https://app.townsquare11.com", "townsquare11.com"));
            _probe.Slow(TimeSpan.FromSeconds(30), _time);
            using var aborted = new CancellationTokenSource();

            var pending = Service().GetAsync(aborted.Token);
            await _probe.WaitForStartedAsync(2);
            await aborted.CancelAsync();

            await FluentActions.Awaiting(() => pending.WaitAsync(TimeSpan.FromSeconds(10))).Should().ThrowAsync<OperationCanceledException>();
            _cache.Writes.Should().BeEmpty();
        }

        // ─── Re-check (H11, C8, E9, E10, C3, C12) ────────────────────────────────

        [Fact]
        public async Task RecheckAsync_E9_FirstSkipsTheCache_SecondWithinAMinuteIsAnsweredFromIt()
        {
            using var _ = new BlocksTestContext(tenantId: TenantId);
            GivenApplications(
                Verified("https://app.townsquare11.com", "townsquare11.com"),
                Verified("https://shop.clubmart.io", "clubmart.io"));
            _cache.Put("domain-certificates::host::app.townsquare11.com", Cached(Facts(Now.AddDays(4)), Now.AddMinutes(-30)));
            _probe.AnswerAll(Facts(Now.AddDays(80)));
            var service = Service();

            var first = await service.RecheckAsync(new RecheckCertificatesRequest { Domain = "https://app.townsquare11.com" }, CancellationToken.None);

            first.IsSuccess.Should().BeTrue();
            first.Domains.Should().ContainSingle().Which.Domain.Should().Be("https://app.townsquare11.com");
            first.Domains[0].DomainCertificate.State.Should().Be("valid");
            first.Domains[0].DomainCertificate.CheckedAt.Should().Be(Now);
            _probe.Calls.Should().BeEquivalentTo("app.townsquare11.com", "blocksapi.townsquare11.com");
            _cache.RecheckClaims.Should().Equal(("domain-certificates::recheck::t1", TimeSpan.FromSeconds(60)));
            _cache.Writes.Select(w => w.Key).Should().BeEquivalentTo(
                "domain-certificates::host::app.townsquare11.com", "domain-certificates::host::blocksapi.townsquare11.com");

            _time.Advance(TimeSpan.FromSeconds(30));
            _probe.Calls.Clear();
            var second = await service.RecheckAsync(new RecheckCertificatesRequest { Domain = "app.townsquare11.com" }, CancellationToken.None);

            second.IsSuccess.Should().BeTrue();
            second.Errors.Should().BeNullOrEmpty();
            second.Domains.Single().DomainCertificate.CheckedAt.Should().Be(Now);
            _probe.Calls.Should().BeEmpty();
        }

        [Fact]
        public async Task RecheckAsync_C8_WithinTheMinute_ChecksOnlyHostsTheCacheLacks()
        {
            using var _ = new BlocksTestContext(tenantId: TenantId);
            GivenApplications(Verified("https://app.townsquare11.com", "townsquare11.com"));
            _cache.ClaimRecheck("domain-certificates::recheck::t1");
            _cache.Put("domain-certificates::host::app.townsquare11.com", Cached(Facts(Now.AddDays(4)), Now.AddMinutes(-2)));
            _probe.AnswerAll(Facts(Now.AddDays(80)));

            var response = await Service().RecheckAsync(new RecheckCertificatesRequest { Domain = "https://app.townsquare11.com" }, CancellationToken.None);

            response.IsSuccess.Should().BeTrue();
            _probe.Calls.Should().Equal("blocksapi.townsquare11.com");
            response.Domains.Single().DomainCertificate.CheckedAt.Should().Be(Now.AddMinutes(-2));
        }

        [Theory]
        [InlineData(null, "invalid_domain", " is not a valid domain name.")]
        [InlineData("", "invalid_domain", " is not a valid domain name.")]
        [InlineData("not a host!", "invalid_domain", "not a host! is not a valid domain name.")]
        [InlineData("https://other-project.com", "domain_not_found", "other-project.com is not registered on this project.")]
        [InlineData("https://beta.townsquare11.com", "domain_not_checkable", "Certificates are checked only for verified custom domains.")]
        [InlineData("selise-club.slsblx.com", "domain_not_checkable", "Certificates are checked only for verified custom domains.")]
        public async Task RecheckAsync_Errors(string? domain, string key, string message)
        {
            using var _ = new BlocksTestContext(tenantId: TenantId);
            GivenApplications(
                Verified("https://app.townsquare11.com", "townsquare11.com"),
                new Applications { Domain = "https://beta.townsquare11.com", CookieDomain = "townsquare11.com", IsDomainVerified = false, DomainType = DomainType.Custom },
                Verified("https://selise-club.slsblx.com", "slsblx.com", DomainType.Unspecified));

            var response = await Service().RecheckAsync(new RecheckCertificatesRequest { Domain = domain }, CancellationToken.None);

            response.IsSuccess.Should().BeFalse();
            response.Errors.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, string>(key, message));
            _probe.Calls.Should().BeEmpty();
            _cache.RecheckClaims.Should().BeEmpty();
        }

        [Fact]
        public async Task RecheckAsync_C3_ADomainOfAnotherProject_IsNotFound()
        {
            using var _ = new BlocksTestContext(tenantId: TenantId);
            GivenApplications(Verified("https://app.townsquare11.com", "townsquare11.com"));
            _tenants.Setup(t => t.GetTenantByID("t2")).Returns(new Tenant
            {
                DbConnectionString = "mongodb://x",
                JwtTokenParameters = new JwtTokenParameters { IssueDate = Now, PrivateCertificatePassword = "pwd" },
                TenantId = "t2",
                Applications = [Verified("https://shop.clubmart.io", "clubmart.io")],
            });

            var response = await Service().RecheckAsync(new RecheckCertificatesRequest { Domain = "https://shop.clubmart.io" }, CancellationToken.None);

            response.Errors.Should().ContainKey("domain_not_found");
            _tenants.Verify(t => t.GetTenantByID("t2"), Times.Never);
        }

        [Fact]
        public async Task RecheckAsync_NoTenant_ReturnsProjectNotFound()
        {
            using var _ = new BlocksTestContext(tenantId: TenantId);
            _tenants.Setup(t => t.GetTenantByID(It.IsAny<string>())).Returns((Tenant?)null);

            var response = await Service().RecheckAsync(new RecheckCertificatesRequest { Domain = "app.townsquare11.com" }, CancellationToken.None);

            response.Errors.Should().ContainKey("project_not_found");
        }

        // ─── Redis down, unexpected failures, no raw details (C14, C17) ───────────

        [Fact]
        public async Task C14_RedisDown_ChecksAnyway_NoRateLimit_OneWarningPerRequest()
        {
            using var _ = new BlocksTestContext(tenantId: TenantId);
            GivenApplications(Verified("https://app.townsquare11.com", "townsquare11.com"));
            _cache.Broken = true;
            _probe.AnswerAll(Facts(Now.AddDays(60)));
            var service = Service();

            var listed = await service.GetAsync(CancellationToken.None);
            listed.IsSuccess.Should().BeTrue();
            listed.Domains.Single().State.Should().Be("valid");
            _logger.Warnings.Should().ContainSingle(w => w.Contains("cache"));

            _probe.Calls.Clear();
            (await service.RecheckAsync(new RecheckCertificatesRequest { Domain = "app.townsquare11.com" }, CancellationToken.None)).IsSuccess.Should().BeTrue();
            (await service.RecheckAsync(new RecheckCertificatesRequest { Domain = "app.townsquare11.com" }, CancellationToken.None)).IsSuccess.Should().BeTrue();

            _probe.Calls.Should().HaveCount(4, because: "without Redis every re-check checks both hosts again");
            _logger.Warnings.Count(w => w.Contains("cache")).Should().Be(3);
        }

        [Fact]
        public async Task C17_ProbeThrowing_GivesAProblemCode_WithoutTheMessageOrAddress()
        {
            using var _ = new BlocksTestContext(tenantId: TenantId);
            GivenApplications(Verified("https://app.townsquare11.com", "townsquare11.com"));
            _probe.AnswerAll(Facts(Now.AddDays(60)));
            _probe.Throw("app.townsquare11.com", new InvalidOperationException("connect to 203.0.113.9 failed: secret detail"));

            var response = await Service().GetAsync(CancellationToken.None);

            var item = response.Domains.Single();
            item.DomainCertificate.State.Should().Be("unknown");
            item.DomainCertificate.Problem.Should().Be("handshake_failed");
            JsonSerializer.Serialize(response).Should().NotContain("203.0.113.9").And.NotContain("secret detail");
            _logger.All.Should().NotContain(l => l.Contains("203.0.113.9") || l.Contains("secret detail"));
        }

        [Fact]
        public async Task C17_UnexpectedFailure_ReturnsCertificatesUnavailable_WithoutTheMessage()
        {
            using var _ = new BlocksTestContext(tenantId: TenantId);
            _tenants.Setup(t => t.GetTenantByID(It.IsAny<string>())).Throws(new InvalidOperationException("mongodb://user:pass@10.1.2.3 refused"));

            var listed = await Service().GetAsync(CancellationToken.None);
            var rechecked = await Service().RecheckAsync(new RecheckCertificatesRequest { Domain = "app.townsquare11.com" }, CancellationToken.None);

            foreach (var response in new[] { listed, rechecked })
            {
                response.IsSuccess.Should().BeFalse();
                response.Errors.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, string>(
                    "certificates_unavailable", "Certificates couldn't be checked. Try again later."));
            }
            _logger.All.Should().NotContain(l => l.Contains("10.1.2.3") || l.Contains("pass"));
            _logger.Errors.Should().HaveCount(2);
        }

        [Fact]
        public void Constructor_DefaultsToTheRealProbeAndClock()
        {
            var service = new CustomDomainCertificateService(
                _logger, _tenants.Object, new ConfigurationBuilder().Build(), _cache.Client);

            service.Should().NotBeNull();
        }

        private static string Cached(TlsProbeResult result, DateTime checkedAt)
        {
            result.CheckedAt = checkedAt;
            return JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }

        // ─── Fakes ───────────────────────────────────────────────────────────────

        /// <summary>Answers per host; records every call and how many ran at once.</summary>
        private sealed class FakeProbe : ITlsCertificateProbe
        {
            private readonly ConcurrentDictionary<string, Func<CancellationToken, Task<TlsProbeResult>>> _answers = new();
            private Func<string, CancellationToken, Task<TlsProbeResult>>? _default;
            private int _running;
            private int _maxConcurrent;
            private int _started;

            public List<string> Calls { get; } = new();
            public int MaxConcurrent => Volatile.Read(ref _maxConcurrent);
            public int Started => Volatile.Read(ref _started);

            public void Answer(string host, TlsProbeResult result) => _answers[host] = _ => Task.FromResult(Copy(result));

            public void AnswerAll(TlsProbeResult result) => _default = (_, _) => Task.FromResult(Copy(result));

            public void Throw(string host, Exception ex) => _answers[host] = _ => Task.FromException<TlsProbeResult>(ex);

            /// <summary>Hosts (all when none are named) that answer only after <paramref name="delay"/> on the fake clock.</summary>
            public void Slow(TimeSpan delay, TimeProvider time, params string[] hosts)
            {
                async Task<TlsProbeResult> Wait(CancellationToken token)
                {
                    await Task.Delay(delay, time, token);
                    return Copy(TlsProbeResult.Failure("refused"));
                }

                if (hosts.Length == 0) _default = (_, token) => Wait(token);
                foreach (var host in hosts) _answers[host] = Wait;
            }

            public async Task WaitForStartedAsync(int count)
            {
                var until = DateTime.UtcNow.AddSeconds(10);
                while (Started < count && DateTime.UtcNow < until) await Task.Delay(10);
                Started.Should().BeGreaterThanOrEqualTo(count);
                // Let the remaining continuations settle before the clock moves.
                await Task.Delay(50);
            }

            public async Task<TlsProbeResult> CheckAsync(string host, CancellationToken cancellationToken)
            {
                lock (Calls) Calls.Add(host);
                Interlocked.Increment(ref _started);
                var running = Interlocked.Increment(ref _running);
                int seen;
                while (running > (seen = Volatile.Read(ref _maxConcurrent)) && Interlocked.CompareExchange(ref _maxConcurrent, running, seen) != seen)
                {
                }

                // A check stops counting once it answers or is told to stop, whichever comes first.
                var stopped = 0;
                void Stop()
                {
                    if (Interlocked.Exchange(ref stopped, 1) == 0) Interlocked.Decrement(ref _running);
                }

                using var registration = cancellationToken.Register(Stop);
                try
                {
                    if (_answers.TryGetValue(host, out var answer)) return await answer(cancellationToken);
                    if (_default is not null) return await _default(host, cancellationToken);
                    return Copy(Facts(Now.AddDays(60)));
                }
                finally
                {
                    Stop();
                }
            }

            private static TlsProbeResult Copy(TlsProbeResult r) => new()
            {
                Problem = r.Problem,
                NotBefore = r.NotBefore,
                NotAfter = r.NotAfter,
                Issuer = r.Issuer,
                DnsNames = r.DnsNames.ToList(),
                PolicyErrors = r.PolicyErrors,
            };
        }

        /// <summary>ICacheClient over a dictionary; <see cref="Broken"/> makes every call throw.</summary>
        private sealed class FakeCache
        {
            private readonly ConcurrentDictionary<string, string> _values = new();
            private readonly Mock<ICacheClient> _client = new();
            private readonly Mock<IDatabase> _database = new();

            public bool Broken { get; set; }
            public List<(string Key, long Ttl)> Writes { get; } = new();
            public List<(string Key, TimeSpan? Ttl)> RecheckClaims { get; } = new();
            public ICacheClient Client => _client.Object;

            public FakeCache()
            {
                _client.Setup(c => c.GetStringValueAsync(It.IsAny<string>())).Returns<string>(key =>
                {
                    if (Broken) throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "no redis");
                    return Task.FromResult(_values.TryGetValue(key, out var v) ? v : null!);
                });
                _client.Setup(c => c.AddStringValueAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<long>())).Returns<string, string, long>((key, value, ttl) =>
                {
                    if (Broken) throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "no redis");
                    _values[key] = value;
                    lock (Writes) Writes.Add((key, ttl));
                    return Task.FromResult(true);
                });
                _client.Setup(c => c.CacheDatabase()).Returns(() =>
                {
                    if (Broken) throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "no redis");
                    return _database.Object;
                });
                _database.Setup(d => d.StringSetAsync(It.IsAny<RedisKey>(), It.IsAny<RedisValue>(), It.IsAny<TimeSpan?>(), When.NotExists))
                    .Returns<RedisKey, RedisValue, TimeSpan?, When>((key, value, ttl, _) =>
                    {
                        lock (RecheckClaims) RecheckClaims.Add((key.ToString(), ttl));
                        return Task.FromResult(_values.TryAdd(key.ToString(), value.ToString()));
                    });
            }

            public void Put(string key, string value) => _values[key] = value;

            public void ClaimRecheck(string key) => _values[key] = "1";

            public string? Get(string key) => _values.TryGetValue(key, out var v) ? v : null;
        }

        /// <summary>A clock that moves only when told to, firing its timers in order.</summary>
        private sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
        {
            private readonly List<ManualTimer> _timers = new();
            private DateTimeOffset _now = start;

            public override DateTimeOffset GetUtcNow()
            {
                lock (_timers) return _now;
            }

            public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            {
                var timer = new ManualTimer(this, callback, state);
                timer.Change(dueTime, period);
                return timer;
            }

            public void Advance(TimeSpan by)
            {
                List<ManualTimer> due;
                lock (_timers)
                {
                    _now += by;
                    due = _timers.Where(t => t.DueAt <= _now).OrderBy(t => t.DueAt).ToList();
                    foreach (var timer in due) _timers.Remove(timer);
                }
                foreach (var timer in due) timer.Fire();
            }

            private void Schedule(ManualTimer timer, TimeSpan dueTime)
            {
                lock (_timers)
                {
                    _timers.Remove(timer);
                    if (dueTime == Timeout.InfiniteTimeSpan) return;
                    timer.DueAt = _now + dueTime;
                    _timers.Add(timer);
                }
            }

            private void Cancel(ManualTimer timer)
            {
                lock (_timers) _timers.Remove(timer);
            }

            private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer
            {
                public DateTimeOffset DueAt { get; set; }

                public bool Change(TimeSpan dueTime, TimeSpan period)
                {
                    owner.Schedule(this, dueTime);
                    return true;
                }

                public void Fire() => callback(state);

                public void Dispose() => owner.Cancel(this);

                public ValueTask DisposeAsync()
                {
                    Dispose();
                    return ValueTask.CompletedTask;
                }
            }
        }

        /// <summary>Keeps every formatted log line, so tests can count warnings and look for leaks.</summary>
        private sealed class ListLogger : ILogger<CustomDomainCertificateService>
        {
            private readonly ConcurrentQueue<(LogLevel Level, string Text)> _lines = new();

            public IEnumerable<string> All => _lines.Select(l => l.Text);
            public List<string> Warnings => _lines.Where(l => l.Level == LogLevel.Warning).Select(l => l.Text).ToList();
            public List<string> Errors => _lines.Where(l => l.Level == LogLevel.Error).Select(l => l.Text).ToList();

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                _lines.Enqueue((logLevel, formatter(state, exception) + (exception is null ? string.Empty : " " + exception)));
        }
    }
}
