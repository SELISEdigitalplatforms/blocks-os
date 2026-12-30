using Api.Composition.BillingGuard;
using Blocks.Billing;
using Blocks.TestSupport;
using FluentAssertions;
using Identifier.DomainService.Entities;
using Identifier.DomainService.People;
using Identifier.DomainService.Projects;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Moq;

namespace Api.Tests.Composition;

/// <summary>The people billing's iam.member.add rule counts: the project's team, each person once, and only newcomers as added.</summary>
public sealed class TeamMemberUsageCounterTests
{
    private readonly Mock<IPeopleRepository> _people = new();
    private readonly Mock<IProjectRepository> _projects = new();

    public TeamMemberUsageCounterTests()
    {
        _projects.Setup(p => p.GetProjectIdsByGroupId("group")).ReturnsAsync(["dev", "prod"]);
        _people.Setup(p => p.GetTeamAsync(It.Is<List<string>>(t => t.Count == 2))).ReturnsAsync(
        [
            Row("owner", "owner@x.com", "dev", creator: true), Row("owner", "owner@x.com", "prod", creator: true),
            Row("u1", "Ada@x.com", "dev"), Row("u2", "pending@x.com", "dev", confirmed: false),
        ]);
    }

    private static ProjectPeople Row(string userId, string email, string tenantId, bool creator = false, bool confirmed = true) =>
        new() { ItemId = Guid.NewGuid().ToString(), UserId = userId, Email = email, TenantId = tenantId, IsCreator = creator, IsInvitationConfirmed = confirmed };

    private Task<BillingUsageCount> CountAsync(object request)
    {
        var action = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());
        var executing = new ActionExecutingContext(action, [], new Dictionary<string, object?> { ["request"] = request }, controller: new object());
        return new TeamMemberUsageCounter(_people.Object, _projects.Object).CountAsync(executing, CancellationToken.None);
    }

    private static InviteRequest Invite(params string[] emails) => new()
    {
        GroupId = "group",
        Invitations = emails.ToDictionary(e => e, _ => new List<EnviromentDetails> { new() { TenantId = "dev" } }),
    };

    [Fact]
    public async Task Counts_each_person_once_with_the_owner_and_open_invitations_and_adds_only_newcomers()
    {
        var count = await CountAsync(Invite("new@x.com", "NEW@x.com ", "other@x.com", "ada@x.com"));

        count.Should().Be(new BillingUsageCount(3, Adds: 2));
    }

    [Fact]
    public async Task More_environments_for_someone_in_the_team_add_nothing() =>
        (await CountAsync(Invite("ADA@x.com", "pending@x.com"))).AddsNothing.Should().BeTrue();

    [Fact]
    public async Task An_entry_without_environments_adds_nothing()
    {
        var request = new InviteRequest { GroupId = "group", Invitations = new() { ["new@x.com"] = [] } };

        (await CountAsync(request)).AddsNothing.Should().BeTrue();
    }

    [Theory]
    [InlineData("ada@x.com", true)]
    [InlineData("outsider@x.com", false)]
    public async Task A_new_owner_counts_only_when_not_in_the_team_yet(string email, bool addsNothing)
    {
        var count = await CountAsync(new TransferOwnershipRequest { TenantGroupId = "group", TransferToUserEmail = email });

        count.Should().Be(addsNothing ? BillingUsageCount.Nothing : new BillingUsageCount(3, Adds: 1));
    }

    [Fact]
    public async Task An_unknown_project_is_left_to_the_action()
    {
        _projects.Setup(p => p.GetProjectIdsByGroupId("group")).ReturnsAsync([]);

        (await CountAsync(Invite("new@x.com"))).AddsNothing.Should().BeTrue();
    }
}
