using System.Net;
using System.Reflection;
using System.Text.Json;
using Api.Controllers.Os;
using Billing.Core.Catalog;
using Billing.Core.Invoicing;
using Billing.Core.Subjects;
using Billing.Core.Subscriptions;
using Billing.Core.Subscriptions.Lifecycle;
using Billing.Core.Usage;
using BillingDriver;
using Blocks.Genesis;
using FluentAssertions;
using Identifier.DomainService.Access;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Moq;
using TermsChange = BillingDriver.TermsChange;

namespace Api.Tests.Os.Controllers;

public sealed class BillingControllerTests
{
    private const string Group = "4F2A9C0D1E2B3C4D5E6F708192A3B4C5";
    private const string SubjectRef = "ext:4f2a9c0d1e2b3c4d5e6f708192a3b4c5";

    private readonly Mock<IBillingDriverService> _billing = new();
    private readonly Mock<IBillingCatalog> _catalog = new();
    private readonly Mock<IBillingPlans> _plans = new();
    private readonly Mock<IBillingSubjects> _subjects = new();
    private readonly Mock<IBillingSubscriptions> _subscriptions = new();
    private readonly Mock<IBillingUsage> _usage = new();
    private readonly Mock<IBillingInvoices> _invoices = new();
    private readonly List<BillingCallContext> _contexts = [];

    public BillingControllerTests()
    {
        _billing.SetupGet(b => b.Catalog).Returns(_catalog.Object);
        _catalog.SetupGet(c => c.Plans).Returns(_plans.Object);
        _billing.SetupGet(b => b.Subjects).Returns(_subjects.Object);
        _billing.SetupGet(b => b.Subscriptions).Returns(_subscriptions.Object);
        _billing.SetupGet(b => b.Usage).Returns(_usage.Object);
        _billing.SetupGet(b => b.Invoices).Returns(_invoices.Object);
    }

    private BillingController Controller(string? workspace = null, bool configured = true) => new(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Billing:Workspace"] = workspace }).Build(),
        configured ? _billing.Object : null);

    private static BillingDriverResponse<T> Ok<T>(T data) => new() { IsSuccess = true, Data = data, StatusCode = HttpStatusCode.OK };

    private static BillingDriverResponse<T> Refused<T>(HttpStatusCode status, string error) =>
        new() { IsSuccess = false, StatusCode = status, Error = error, Message = error };

    private static Subject ProjectSubject() => new() { Id = "sbj_1", ExternalId = Group.ToLowerInvariant(), Name = "Proj", AccountId = "acc_1" };

    private static Subscription Live(string id, SubscriptionStatus status = SubscriptionStatus.Active, long version = 3) =>
        new() { Id = id, Plan = "starter", Option = "monthly", Status = status, Version = version };

    private void SubjectFound() =>
        _subjects.Setup(s => s.GetAsync(It.IsAny<BillingCallContext>(), SubjectRef, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(ProjectSubject()));

    private void Subscriptions(params Subscription[] items) =>
        _subscriptions.Setup(s => s.ListAsync(It.IsAny<BillingCallContext>(), It.Is<SubscriptionListQuery>(q => q.Subject == "sbj_1"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new BillingList<Subscription>(items, null)));

    [Fact]
    public async Task Plans_lists_the_active_plans_in_the_configured_workspace()
    {
        CatalogListQuery? asked = null;
        _plans.Setup(p => p.ListAsync(It.IsAny<BillingCallContext>(), It.IsAny<CatalogListQuery>(), It.IsAny<CancellationToken>()))
            .Callback<BillingCallContext, CatalogListQuery?, CancellationToken>((c, q, _) => { _contexts.Add(c); asked = q; })
            .ReturnsAsync(Ok(new BillingList<BillingPlan>([new BillingPlan(new Plan { Code = "starter" }, true)], null)));

        var result = await Controller("live").PlansAsync(CancellationToken.None);

        var ok = result.Should().BeOfType<OkObjectResult>().Subject;
        ok.Value.Should().BeOfType<BillingDriverResponse<BillingList<BillingPlan>>>().Which.Data!.Items.Should().ContainSingle();
        asked!.Status.Should().Be("ACTIVE");
        _contexts.Should().ContainSingle().Which.Workspace.Should().Be("live");
    }

    [Fact]
    public async Task Workspace_defaults_to_test()
    {
        _plans.Setup(p => p.ListAsync(It.IsAny<BillingCallContext>(), It.IsAny<CatalogListQuery>(), It.IsAny<CancellationToken>()))
            .Callback<BillingCallContext, CatalogListQuery?, CancellationToken>((c, _, _) => _contexts.Add(c))
            .ReturnsAsync(Ok(new BillingList<BillingPlan>([], null)));

        await Controller().PlansAsync(CancellationToken.None);

        _contexts.Should().ContainSingle().Which.Workspace.Should().Be("test");
    }

    [Fact]
    public async Task Without_billing_configured_every_action_answers_503()
    {
        var controller = Controller(configured: false);

        Status(await controller.PlansAsync(CancellationToken.None)).Should().Be(503);
        Status(await controller.ProjectSubscriptionAsync(Group, CancellationToken.None)).Should().Be(503);
        Status(await controller.ProjectUsageAsync(Group, null, null)).Should().Be(503);
        Status(await controller.ProjectInvoicesAsync(Group, null, null, CancellationToken.None)).Should().Be(503);
        Status(await controller.ChangePlanAsync(new ChangeProjectPlanRequest { TenantGroupId = Group, Plan = "pro" }, CancellationToken.None)).Should().Be(503);
    }

    [Fact]
    public async Task ProjectSubscription_answers_the_subject_and_its_subscriptions()
    {
        SubjectFound();
        Subscriptions(Live("sub_1"));

        var result = await Controller().ProjectSubscriptionAsync(Group, CancellationToken.None);

        var body = result.Should().BeOfType<OkObjectResult>().Subject.Value.Should()
            .BeOfType<BillingDriverResponse<ProjectBillingSubscription>>().Subject;
        body.IsSuccess.Should().BeTrue();
        body.Data!.Subject.Id.Should().Be("sbj_1");
        body.Data.Subscriptions.Should().ContainSingle().Which.Id.Should().Be("sub_1");
    }

    [Fact]
    public async Task ProjectSubscription_of_an_unknown_project_is_404_with_the_driver_response()
    {
        var refusal = Refused<Subject>(HttpStatusCode.NotFound, "not_found");
        _subjects.Setup(s => s.GetAsync(It.IsAny<BillingCallContext>(), SubjectRef, It.IsAny<CancellationToken>())).ReturnsAsync(refusal);

        var result = await Controller().ProjectSubscriptionAsync(Group, CancellationToken.None);

        var objectResult = result.Should().BeOfType<ObjectResult>().Subject;
        objectResult.StatusCode.Should().Be(404);
        objectResult.Value.Should().BeSameAs(refusal);
    }

    [Fact]
    public async Task A_missing_tenantGroupId_is_400()
    {
        var result = await Controller().ProjectSubscriptionAsync(" ", CancellationToken.None);

        result.Should().BeOfType<BadRequestObjectResult>().Which.Value.Should().BeOfType<BaseResponse>()
            .Which.Errors.Should().ContainKey("tenantGroupId");
    }

    [Fact]
    public async Task ProjectUsage_asks_for_the_subject_and_the_given_days()
    {
        var from = new DateOnly(2026, 11, 1);
        var to = new DateOnly(2026, 12, 1);
        _usage.Setup(u => u.BySubjectAsync(It.IsAny<BillingCallContext>(), SubjectRef, from, to, null, UsageGroupBy.Scope, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new SubjectUsage("sbj_1", from, to, [])));

        var result = await Controller().ProjectUsageAsync(Group, from, to, byScope: true);

        result.Should().BeOfType<OkObjectResult>();
    }

    [Fact]
    public async Task ProjectUsage_defaults_to_this_month()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        _usage.Setup(u => u.BySubjectAsync(It.IsAny<BillingCallContext>(), SubjectRef, new DateOnly(today.Year, today.Month, 1),
                It.Is<DateOnly>(d => d >= today), null, UsageGroupBy.None, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new SubjectUsage("sbj_1", today, today, [])));

        var result = await Controller().ProjectUsageAsync(Group, null, null);

        result.Should().BeOfType<OkObjectResult>();
    }

    [Fact]
    public async Task ProjectInvoices_lists_the_subjects_invoices()
    {
        _invoices.Setup(i => i.ListAsync(It.IsAny<BillingCallContext>(), It.Is<InvoiceListQuery>(q => q.Subject == SubjectRef && q.After == "c1" && q.Limit == 100),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new BillingList<Invoice>([new Invoice { Id = "inv_1" }], null)));

        var result = await Controller().ProjectInvoicesAsync(Group, "c1", 500, CancellationToken.None);

        result.Should().BeOfType<OkObjectResult>();
    }

    [Fact]
    public async Task A_billing_failure_is_503_and_a_validation_refusal_400()
    {
        _invoices.Setup(i => i.ListAsync(It.IsAny<BillingCallContext>(), It.IsAny<InvoiceListQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Refused<BillingList<Invoice>>(HttpStatusCode.ServiceUnavailable, "unavailable"));
        Status(await Controller().ProjectInvoicesAsync(Group, null, null, CancellationToken.None)).Should().Be(503);

        _invoices.Setup(i => i.ListAsync(It.IsAny<BillingCallContext>(), It.IsAny<InvoiceListQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Refused<BillingList<Invoice>>((HttpStatusCode)422, "invalid_cursor"));
        Status(await Controller().ProjectInvoicesAsync(Group, null, null, CancellationToken.None)).Should().Be(400);
    }

    [Fact]
    public async Task ChangePlan_preview_changes_nothing_and_sends_no_key()
    {
        SubjectFound();
        Subscriptions(Live("sub_1"), Live("sub_old", SubscriptionStatus.Cancelled));
        _subscriptions.Setup(s => s.ChangePlanAsync(It.IsAny<BillingCallContext>(), "sub_1", It.Is<ChangePlanRequest>(r => r.Plan == "pro" && r.Option == "yearly"),
                true, null, It.IsAny<CancellationToken>()))
            .Callback<BillingCallContext, string, ChangePlanRequest, bool, long?, CancellationToken>((c, _, _, _, _, _) => _contexts.Add(c))
            .ReturnsAsync(Ok<TermsChange>(null!));

        var result = await Controller().ChangePlanAsync(
            new ChangeProjectPlanRequest { TenantGroupId = Group, Plan = "pro", Option = "yearly", Preview = true }, CancellationToken.None);

        result.Should().BeOfType<OkObjectResult>();
        _contexts.Should().ContainSingle().Which.IdempotencyKey.Should().BeNull();
    }

    [Fact]
    public async Task ChangePlan_uses_a_key_derived_from_the_subscription_version()
    {
        SubjectFound();
        Subscriptions(Live("sub_1", version: 7));
        _subscriptions.Setup(s => s.ChangePlanAsync(It.IsAny<BillingCallContext>(), "sub_1", It.IsAny<ChangePlanRequest>(), false, null, It.IsAny<CancellationToken>()))
            .Callback<BillingCallContext, string, ChangePlanRequest, bool, long?, CancellationToken>((c, _, _, _, _, _) => _contexts.Add(c))
            .ReturnsAsync(Ok<TermsChange>(null!));

        await Controller().ChangePlanAsync(new ChangeProjectPlanRequest { TenantGroupId = Group, Plan = "pro" }, CancellationToken.None);
        await Controller().ChangePlanAsync(new ChangeProjectPlanRequest { TenantGroupId = Group, Plan = "pro" }, CancellationToken.None);

        _contexts.Should().HaveCount(2);
        _contexts[0].IdempotencyKey.Should().Be("os-change-plan-sub_1-v7-pro-").And.Be(_contexts[1].IdempotencyKey);
    }

    [Fact]
    public async Task ChangePlan_refuses_a_subscription_of_another_project()
    {
        SubjectFound();
        Subscriptions(Live("sub_1"));

        var result = await Controller().ChangePlanAsync(
            new ChangeProjectPlanRequest { TenantGroupId = Group, Plan = "pro", SubscriptionId = "sub_of_someone_else" }, CancellationToken.None);

        Status(result).Should().Be(404);
        _subscriptions.Verify(s => s.ChangePlanAsync(It.IsAny<BillingCallContext>(), It.IsAny<string>(), It.IsAny<ChangePlanRequest>(),
            It.IsAny<bool>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ChangePlan_with_several_live_subscriptions_needs_one_named()
    {
        SubjectFound();
        Subscriptions(Live("sub_1"), Live("sub_2"));

        Status(await Controller().ChangePlanAsync(new ChangeProjectPlanRequest { TenantGroupId = Group, Plan = "pro" }, CancellationToken.None))
            .Should().Be(409);
    }

    [Fact]
    public async Task ChangePlan_passes_a_driver_conflict_through()
    {
        SubjectFound();
        Subscriptions(Live("sub_1"));
        _subscriptions.Setup(s => s.ChangePlanAsync(It.IsAny<BillingCallContext>(), "sub_1", It.IsAny<ChangePlanRequest>(), false, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Refused<TermsChange>(HttpStatusCode.Conflict, "subscription_invalid"));

        var result = await Controller().ChangePlanAsync(new ChangeProjectPlanRequest { TenantGroupId = Group, Plan = "pro" }, CancellationToken.None);

        var objectResult = result.Should().BeOfType<ObjectResult>().Subject;
        objectResult.StatusCode.Should().Be(409);
        objectResult.Value.Should().BeAssignableTo<BaseResponse>();
    }

    [Theory]
    [InlineData(nameof(BillingController.PlansAsync), "blocks-billing::catalog::read", null, false)]
    [InlineData(nameof(BillingController.ProjectSubscriptionAsync), "blocks-billing::subscriptions::read", "settings::view", false)]
    [InlineData(nameof(BillingController.ProjectUsageAsync), "blocks-billing::usage::read", "settings::view", false)]
    [InlineData(nameof(BillingController.ProjectInvoicesAsync), "blocks-billing::invoices::read", "settings::view", false)]
    [InlineData(nameof(BillingController.ChangePlanAsync), "blocks-billing::subscriptions::write", "", true)]
    public void Actions_need_billings_permission_and_the_project_grant(string action, string permission, string? policy, bool ownerOnly)
    {
        var method = typeof(BillingController).GetMethod(action)!;
        method.GetCustomAttribute<ActionNameAttribute>()!.Name.Should().Be(action[..^"Async".Length]);

        method.GetCustomAttribute<ProtectedEndPointAttribute>()!.ResourceName.Should().Be(permission);
        var projectPolicy = method.GetCustomAttribute<ProjectPolicyAttribute>();
        if (policy is null)
        {
            projectPolicy.Should().BeNull();
        }
        else
        {
            projectPolicy!.Policy.Should().Be(policy);
            projectPolicy.OwnerOnly.Should().Be(ownerOnly);
        }
    }

    [Fact]
    public void The_driver_response_serializes()
    {
        var response = Ok(new ProjectBillingSubscription(ProjectSubject(), [Live("sub_1")]));

        var json = JsonSerializer.Serialize<object>(response, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        json.Should().Contain("\"sbj_1\"").And.Contain("\"sub_1\"");
    }

    private static int? Status(IActionResult result) => (result as ObjectResult)?.StatusCode;
}
