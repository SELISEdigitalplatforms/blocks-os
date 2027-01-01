using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Identifier.DomainService.Dtos;
using Identifier.DomainService.Entities;
using Identifier.DomainService.People;
using Blocks.TestSupport;
using Moq;

namespace Identifier.DomainService.Tests.Integration
{
    /// <summary>
    /// os#598 (spec of os#656 §6.2): the search by email matches the email of the user account, which the list shows,
    /// and only among the project's members, like the search by name. The copy on the member row is not read.
    /// </summary>
    public partial class PeopleRepositoryTests
    {
        private async Task<(List<GetProjectPeople> peoples, long totalCount, long peoplesTotalCount)> SearchByEmailAsync(
            string suffix, string text, Action<GetPeoplesRequest>? adjust = null)
        {
            var request = new GetPeoplesRequest
            {
                ProjectGroupId = "grp-" + suffix,
                Page = 0,
                PageSize = 10,
                Filter = text,
                SearchField = PeopleSearchFields.Email
            };
            adjust?.Invoke(request);
            var (peoples, totalCount, peoplesTotalCount, _) = await NewRepository().GetPeoplesAsync(request).ConfigureAwait(false);
            return (peoples, totalCount, peoplesTotalCount);
        }

        private void ProjectHas(string suffix, params string[] tenants)
            => _projectRepo.Setup(r => r.GetProjectIdsByGroupId("grp-" + suffix)).ReturnsAsync(tenants.ToList());

        [Theory]
        [InlineData("")]
        [InlineData("old.address@example.com")]
        public async Task SearchByEmailFindsTheOwnerByTheAccountEmailWhateverTheMemberRowHoldsH6Async(string rowEmail)
        {
            var suffix = Guid.NewGuid().ToString("N");
            var tenantA = "tA-" + suffix;
            var tenantB = "tB-" + suffix;
            var owner = "owner-" + suffix;
            using var _ = new IntegrationContext("ctx-" + suffix, userId: owner);
            ProjectHas(suffix, tenantA, tenantB);

            await InsertPeopleAsync(
                Person(owner, tenantA, rowEmail, creator: true),
                Person(owner, tenantB, rowEmail, creator: true),
                Person("member-" + suffix, tenantA, "mike.member@example.com")).ConfigureAwait(false);
            await InsertUsersAsync(
                NewUser(owner, "olivia.owner@example.com", "Olivia", "Owner"),
                NewUser("member-" + suffix, "mike.member@example.com", "Mike", "Member")).ConfigureAwait(false);

            var (peoples, totalCount, peoplesTotalCount) = await SearchByEmailAsync(suffix, "olivia.owner@example.com").ConfigureAwait(false);

            peoples.Should().HaveCount(2).And.OnlyContain(p => p.peopleDetails.UserId == owner);
            peoples.Should().OnlyContain(p => p.peopleDetails.Email == "olivia.owner@example.com" && p.IsCreator);
            totalCount.Should().Be(2);
            peoplesTotalCount.Should().Be(1);
        }

        [Fact]
        public async Task SearchByEmailFindsAnInvitedPersonWhoHasNotAcceptedYetH7Async()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var tenant = "t-" + suffix;
            using var _ = new IntegrationContext("ctx-" + suffix);
            ProjectHas(suffix, tenant);

            var pending = NewUser("pending-" + suffix, "paula.pending@example.com", "", "");
            pending.Active = false;
            pending.IsVerified = false;
            await InsertPeopleAsync(
                Person(pending.ItemId, tenant, "", confirmed: false),
                Person("u2-" + suffix, tenant, "other@example.com")).ConfigureAwait(false);
            await InsertUsersAsync(pending, NewUser("u2-" + suffix, "other@example.com", "O", "Ther")).ConfigureAwait(false);

            var (peoples, _, peoplesTotalCount) = await SearchByEmailAsync(suffix, "paula.pending@example.com").ConfigureAwait(false);

            peoplesTotalCount.Should().Be(1);
            peoples.Should().ContainSingle().Which.IsInvitationConfirmed.Should().BeFalse();
            peoples[0].peopleDetails.Email.Should().Be("paula.pending@example.com");
        }

        [Theory]
        [InlineData("OLIVIA.own")]
        [InlineData("Owner@EXAMPLE")]
        [InlineData("  olivia.OWNER  ")]
        public async Task SearchByEmailMatchesAPartOfTheAddressInAnyCaseH8Async(string text)
        {
            var suffix = Guid.NewGuid().ToString("N");
            var tenant = "t-" + suffix;
            using var _ = new IntegrationContext("ctx-" + suffix);
            ProjectHas(suffix, tenant);

            await InsertPeopleAsync(
                Person("owner-" + suffix, tenant, "", creator: true),
                Person("u2-" + suffix, tenant, "bob@example.com")).ConfigureAwait(false);
            await InsertUsersAsync(
                NewUser("owner-" + suffix, "olivia.owner@example.com", "Olivia", "Owner"),
                NewUser("u2-" + suffix, "bob@example.com", "Bob", "B")).ConfigureAwait(false);

            var (peoples, _, peoplesTotalCount) = await SearchByEmailAsync(suffix, text).ConfigureAwait(false);

            peoplesTotalCount.Should().Be(1);
            peoples.Should().ContainSingle().Which.peopleDetails.Email.Should().Be("olivia.owner@example.com");
        }

        [Theory]
        [InlineData("ann.lee", "ann.lee@example.com")]
        [InlineData("ann+lee", "ann+lee@example.com")]
        public async Task SearchByEmailMatchesADotOrPlusOnlyAsThatCharacterC4Async(string text, string expected)
        {
            var suffix = Guid.NewGuid().ToString("N");
            var tenant = "t-" + suffix;
            using var _ = new IntegrationContext("ctx-" + suffix);
            ProjectHas(suffix, tenant);

            var addresses = new[] { "ann.lee@example.com", "annxlee@example.com", "ann+lee@example.com", "annnlee@example.com" };
            await InsertPeopleAsync(addresses.Select((email, i) => Person($"u{i}-{suffix}", tenant, email)).ToArray()).ConfigureAwait(false);
            await InsertUsersAsync(addresses.Select((email, i) => NewUser($"u{i}-{suffix}", email, "Ann", "Lee")).ToArray()).ConfigureAwait(false);

            var (peoples, _, peoplesTotalCount) = await SearchByEmailAsync(suffix, text).ConfigureAwait(false);

            peoplesTotalCount.Should().Be(1);
            peoples.Should().ContainSingle().Which.peopleDetails.Email.Should().Be(expected);
        }

        [Fact]
        public async Task SearchByEmailNeverReturnsOrCountsAUserWhoIsNotAMemberC5Async()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var tenant = "t-" + suffix;
            var otherProject = "other-" + suffix;
            using var _ = new IntegrationContext("ctx-" + suffix);
            ProjectHas(suffix, tenant);

            await InsertPeopleAsync(
                Person("member-" + suffix, tenant, "shared.name@example.com"),
                // A member of another project only, whose row even carries the searched text.
                Person("stranger-" + suffix, otherProject, "shared.name@example.org")).ConfigureAwait(false);
            await InsertUsersAsync(
                NewUser("member-" + suffix, "shared.name@example.com", "Mem", "Ber"),
                NewUser("stranger-" + suffix, "shared.name@example.org", "Stran", "Ger"),
                // A user without any member row at all.
                NewUser("nobody-" + suffix, "shared.name@example.net", "No", "Body")).ConfigureAwait(false);

            var (peoples, totalCount, peoplesTotalCount) = await SearchByEmailAsync(suffix, "shared.name@").ConfigureAwait(false);

            peoples.Should().ContainSingle().Which.peopleDetails.UserId.Should().Be("member-" + suffix);
            totalCount.Should().Be(1);
            peoplesTotalCount.Should().Be(1);
        }

        [Fact]
        public async Task SearchByEmailWithAnEnvironmentFilterCountsOnlyMatchingRowsC6Async()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var tenantA = "tA-" + suffix;
            var tenantB = "tB-" + suffix;
            using var _ = new IntegrationContext("ctx-" + suffix);
            ProjectHas(suffix, tenantA, tenantB);

            await InsertPeopleAsync(
                Person("both-" + suffix, tenantA, ""),
                Person("both-" + suffix, tenantB, ""),
                Person("onlyB-" + suffix, tenantB, "")).ConfigureAwait(false);
            await InsertUsersAsync(
                NewUser("both-" + suffix, "team.both@example.com", "Bo", "Th"),
                NewUser("onlyB-" + suffix, "team.onlyb@example.com", "On", "Ly")).ConfigureAwait(false);

            var (peoples, totalCount, peoplesTotalCount) = await SearchByEmailAsync(
                suffix, "team.", r => r.EnvironmentIds = [tenantA]).ConfigureAwait(false);

            peoples.Should().ContainSingle().Which.TenantId.Should().Be(tenantA);
            peoples[0].peopleDetails.UserId.Should().Be("both-" + suffix);
            totalCount.Should().Be(1);
            peoplesTotalCount.Should().Be(1);
        }

        [Fact]
        public async Task SearchByEmailWithAnInvitationFilterCountsOnlyMatchingRowsC6Async()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var tenant = "t-" + suffix;
            using var _ = new IntegrationContext("ctx-" + suffix);
            ProjectHas(suffix, tenant);

            await InsertPeopleAsync(
                Person("conf-" + suffix, tenant, "", confirmed: true),
                Person("pend-" + suffix, tenant, "", confirmed: false)).ConfigureAwait(false);
            await InsertUsersAsync(
                NewUser("conf-" + suffix, "team.conf@example.com", "Co", "Nf"),
                NewUser("pend-" + suffix, "team.pend@example.com", "Pe", "Nd")).ConfigureAwait(false);

            var (peoples, totalCount, peoplesTotalCount) = await SearchByEmailAsync(
                suffix, "team.", r => r.IsInvitationConfirmed = false).ConfigureAwait(false);

            peoples.Should().ContainSingle().Which.peopleDetails.Email.Should().Be("team.pend@example.com");
            totalCount.Should().Be(1);
            peoplesTotalCount.Should().Be(1);
        }

        [Fact]
        public async Task SearchByEmailPagesTheMatchesWithBothCountsC6Async()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var tenantA = "tA-" + suffix;
            var tenantB = "tB-" + suffix;
            using var _ = new IntegrationContext("ctx-" + suffix);
            ProjectHas(suffix, tenantA, tenantB);

            // Three matching people (rows sorted by the row email: a, b, c), one of them in two environments,
            // and one person who does not match.
            await InsertPeopleAsync(
                Person("p1-" + suffix, tenantA, "a@example.com"),
                Person("p1-" + suffix, tenantB, "a@example.com"),
                Person("p2-" + suffix, tenantA, "b@example.com"),
                Person("p3-" + suffix, tenantA, "c@example.com"),
                Person("p4-" + suffix, tenantA, "d@example.com")).ConfigureAwait(false);
            await InsertUsersAsync(
                NewUser("p1-" + suffix, "page.one@example.com", "P", "One"),
                NewUser("p2-" + suffix, "page.two@example.com", "P", "Two"),
                NewUser("p3-" + suffix, "page.three@example.com", "P", "Three"),
                NewUser("p4-" + suffix, "other@example.com", "P", "Four")).ConfigureAwait(false);

            var first = await SearchByEmailAsync(suffix, "page.", r => r.PageSize = 2).ConfigureAwait(false);
            var second = await SearchByEmailAsync(suffix, "page.", r => { r.PageSize = 2; r.Page = 1; }).ConfigureAwait(false);

            first.totalCount.Should().Be(4);
            first.peoplesTotalCount.Should().Be(3);
            first.peoples.Select(p => p.peopleDetails.UserId).Distinct()
                .Should().Equal("p1-" + suffix, "p2-" + suffix);
            first.peoples.Should().HaveCount(3);
            second.totalCount.Should().Be(4);
            second.peoplesTotalCount.Should().Be(3);
            second.peoples.Should().ContainSingle().Which.peopleDetails.UserId.Should().Be("p3-" + suffix);
        }

        [Fact]
        public async Task SearchByEmailDoesNotFindAnAddressThatIsOnlyOnTheMemberRowC7Async()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var tenant = "t-" + suffix;
            using var _ = new IntegrationContext("ctx-" + suffix);
            ProjectHas(suffix, tenant);

            await InsertPeopleAsync(Person("u1-" + suffix, tenant, "former.address@example.com")).ConfigureAwait(false);
            await InsertUsersAsync(NewUser("u1-" + suffix, "current.address@example.com", "Cur", "Rent")).ConfigureAwait(false);

            var (peoples, totalCount, peoplesTotalCount) = await SearchByEmailAsync(suffix, "former.address").ConfigureAwait(false);

            peoples.Should().BeEmpty();
            totalCount.Should().Be(0);
            peoplesTotalCount.Should().Be(0);
        }

        [Fact]
        public async Task SearchByEmailIgnoresATextShorterThanThreeCharactersC8Async()
        {
            var suffix = Guid.NewGuid().ToString("N");
            var tenant = "t-" + suffix;
            using var _ = new IntegrationContext("ctx-" + suffix);
            ProjectHas(suffix, tenant);

            await InsertPeopleAsync(
                Person("u1-" + suffix, tenant, "alice@example.com"),
                Person("u2-" + suffix, tenant, "bob@example.com")).ConfigureAwait(false);
            await InsertUsersAsync(
                NewUser("u1-" + suffix, "alice@example.com", "Alice", "A"),
                NewUser("u2-" + suffix, "bob@example.com", "Bob", "B")).ConfigureAwait(false);

            var (peoples, totalCount, peoplesTotalCount) = await SearchByEmailAsync(suffix, " zq ").ConfigureAwait(false);

            peoples.Should().HaveCount(2);
            totalCount.Should().Be(2);
            peoplesTotalCount.Should().Be(2);
        }
    }
}
