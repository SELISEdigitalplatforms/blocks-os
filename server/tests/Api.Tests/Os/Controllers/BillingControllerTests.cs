using System.Net;
using System.Reflection;
using System.Text.Json;
using Api.Controllers.Os;
using Billing.Core.Accounts;
using Billing.Core.Catalog;
using Billing.Core.Checkout;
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
using CheckoutSessionCreated = Billing.Api.Public.Contracts.CheckoutSessionCreated;
using CreateCheckoutSessionRequest = Billing.Api.Public.Contracts.CreateCheckoutSessionRequest;
using PricingPage = Billing.Api.Public.Contracts.PricingPage;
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
    private readonly Mock<IBillingAccounts> _accounts = new();
    private readonly Mock<IBillingCheckoutSessions> _checkout = new();
    private readonly List<BillingCallContext> _contexts = [];
    private const string CheckoutTemplate = "https://os.example.test/billing/checkout/{id}#k={key}";

    public BillingControllerTests()
    {
        _billing.SetupGet(b => b.Catalog).Returns(_catalog.Object);
        _catalog.SetupGet(c => c.Plans).Returns(_plans.Object);
        _billing.SetupGet(b => b.Subjects).Returns(_subjects.Object);
        _billing.SetupGet(b => b.Subscriptions).Returns(_subscriptions.Object);
        _billing.SetupGet(b => b.Usage).Returns(_usage.Object);
        _billing.SetupGet(b => b.Invoices).Returns(_invoices.Object);
        _billing.SetupGet(b => b.Accounts).Returns(_accounts.Object);
        _billing.SetupGet(b => b.CheckoutSessions).Returns(_checkout.Object);
        AccountIs(new Account { Id = "acc_1", PaymentMethodOnFile = true, DefaultPaymentMethodId = "pm_1" });
        _plans.Setup(p => p.GetAsync(It.IsAny<BillingCallContext>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((BillingCallContext _, string code, CancellationToken _) => Ok(new BillingPlan(new Plan { Code = code }, false)));
    }

    private void PlanIs(string code, PlanType type) =>
        _plans.Setup(p => p.GetAsync(It.IsAny<BillingCallContext>(), code, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new BillingPlan(new Plan { Code = code, Type = type }, false)));

    private BillingController Controller(string? workspace = null, bool configured = true, string? checkoutPage = CheckoutTemplate) => new(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Billing:Workspace"] = workspace,
            ["Billing:Payments:Pages:Checkout"] = checkoutPage,
        }).Build(),
        configured ? _billing.Object : null);

    private void AccountIs(Account account) =>
        _accounts.Setup(a => a.GetAsync(It.IsAny<BillingCallContext>(), "acc_1", It.IsAny<CancellationToken>())).ReturnsAsync(Ok(account));

    private static Account WithoutMethod(CollectionMode mode = CollectionMode.Online) => new() { Id = "acc_1", CollectionMode = mode };

    /// <summary>A preview that bills <paramref name="amount"/> now (or, with <paramref name="scheduled"/>, at the period end).</summary>
    private void PreviewBills(long amount, bool scheduled = false) =>
        _subscriptions.Setup(s => s.ChangePlanAsync(It.IsAny<BillingCallContext>(), "sub_1", It.IsAny<ChangePlanRequest>(), true, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new TermsChange(
                Live("sub_1"),
                [new BillingIntent { Kind = IntentKind.Adjustment, Currency = "CHF", Lines = [new IntentLine { Charge = "base", Amount = amount }] },
                 new BillingIntent { Kind = IntentKind.CreditNote, Currency = "CHF", Lines = [new IntentLine { Charge = "base", Amount = -500 }] }],
                null, scheduled ? new ScheduledEvent { Id = "" } : null, [])));

    private void ChangeSucceeds() =>
        _subscriptions.Setup(s => s.ChangePlanAsync(It.IsAny<BillingCallContext>(), "sub_1", It.IsAny<ChangePlanRequest>(), false, null, It.IsAny<CancellationToken>()))
            .Callback<BillingCallContext, string, ChangePlanRequest, bool, long?, CancellationToken>((c, _, _, _, _, _) => _contexts.Add(c))
            .ReturnsAsync(Ok<TermsChange>(null!));

    private void VerifyNotChanged() =>
        _subscriptions.Verify(s => s.ChangePlanAsync(It.IsAny<BillingCallContext>(), It.IsAny<string>(), It.IsAny<ChangePlanRequest>(),
            false, It.IsAny<long?>(), It.IsAny<CancellationToken>()), Times.Never);

    private static CheckoutSessionCreated Session(string id, CheckoutStatus status = CheckoutStatus.Created, string? url = "default") => new(
        id, url == "default" ? $"https://os.example.test/billing/checkout/{id}#k=secret" : url, status, CheckoutKind.ChangePlan,
        DateTimeOffset.Parse("2026-12-14T10:00:00Z"), 2900, "CHF");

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
    public async Task Workspace_defaults_to_live()
    {
        _plans.Setup(p => p.ListAsync(It.IsAny<BillingCallContext>(), It.IsAny<CatalogListQuery>(), It.IsAny<CancellationToken>()))
            .Callback<BillingCallContext, CatalogListQuery?, CancellationToken>((c, _, _) => _contexts.Add(c))
            .ReturnsAsync(Ok(new BillingList<BillingPlan>([], null)));

        await Controller().PlansAsync(CancellationToken.None);

        _contexts.Should().ContainSingle().Which.Workspace.Should().Be("live");
    }

    private void PlansWithPricingPage(List<string> currencies)
    {
        _plans.Setup(p => p.ListAsync(It.IsAny<BillingCallContext>(), It.Is<CatalogListQuery>(q => q.Status == "ACTIVE"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new BillingList<BillingPlan>(
            [
                new BillingPlan(new Plan { Code = "starter", ProductLine = "platform", ActiveVersion = 2, LadderRank = 0 }, false),
                new BillingPlan(new Plan { Code = "free", ProductLine = "platform", ActiveVersion = 4, LadderRank = 1 }, true),
            ], null)));
        _plans.Setup(p => p.GetVersionAsync(It.IsAny<BillingCallContext>(), "free", 4, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new PlanVersion { Plan = "free", Number = 4, Currency = "CHF" }));
        _catalog.Setup(c => c.PricingPageAsync(It.IsAny<BillingCallContext>(), "platform", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<BillingCallContext, string, string, CancellationToken>((c, _, currency, _) => { _contexts.Add(c); currencies.Add(currency); })
            .ReturnsAsync((BillingCallContext _, string line, string currency, CancellationToken _) => Ok(new PricingPage(line, currency, [], [])));
    }

    [Fact]
    public async Task PlanPreviews_answers_one_pricing_page_per_product_line_in_the_default_plans_currency()
    {
        var currencies = new List<string>();
        PlansWithPricingPage(currencies);

        var result = await Controller("live").PlanPreviewsAsync(null, CancellationToken.None);

        result.Should().BeOfType<OkObjectResult>().Which.Value
            .Should().BeOfType<BillingDriverResponse<IReadOnlyList<PricingPage>>>().Which.Data
            .Should().ContainSingle().Which.ProductLine.Should().Be("platform");
        currencies.Should().Equal("CHF");
        _contexts.Should().ContainSingle().Which.Workspace.Should().Be("live");
    }

    [Fact]
    public async Task PlanPreviews_prices_in_the_currency_asked_for()
    {
        var currencies = new List<string>();
        PlansWithPricingPage(currencies);

        Status(await Controller().PlanPreviewsAsync(" EUR ", CancellationToken.None)).Should().Be(200);

        currencies.Should().Equal("EUR");
        _plans.Verify(p => p.GetVersionAsync(It.IsAny<BillingCallContext>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task PlanPreviews_passes_a_refusal_through()
    {
        PlansWithPricingPage([]);
        _catalog.Setup(c => c.PricingPageAsync(It.IsAny<BillingCallContext>(), "platform", "XX", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Refused<PricingPage>(HttpStatusCode.UnprocessableEntity, "invalid_currency"));

        Status(await Controller().PlanPreviewsAsync("XX", CancellationToken.None)).Should().Be(400);
    }

    [Fact]
    public async Task Without_billing_configured_every_action_answers_503()
    {
        var controller = Controller(configured: false);

        Status(await controller.PlansAsync(CancellationToken.None)).Should().Be(503);
        Status(await controller.PlanPreviewsAsync(null, CancellationToken.None)).Should().Be(503);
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
            .ReturnsAsync(Ok(new BillingList<Invoice>([new Invoice { Id = "inv_1", ShareKey = "pay-key" }], null)));

        var result = await Controller().ProjectInvoicesAsync(Group, "c1", 500, CancellationToken.None);

        var body = result.Should().BeOfType<OkObjectResult>().Subject.Value.Should().BeOfType<BillingDriverResponse<BillingList<Invoice>>>().Subject;
        body.Data!.Items.Should().ContainSingle().Which.ShareKey.Should().BeNull("the pay page's key is not for the console");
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangePlan_refuses_a_custom_plan_as_billings_portal_does(bool preview)
    {
        SubjectFound();
        Subscriptions(Live("sub_1"));
        PlanIs("enterprise", PlanType.Custom);

        var result = await Controller().ChangePlanAsync(
            new ChangeProjectPlanRequest { TenantGroupId = Group, Plan = "enterprise", Preview = preview }, CancellationToken.None);

        Status(result).Should().Be(403);
        result.Should().BeOfType<ObjectResult>().Which.Value.Should().BeOfType<BaseResponse>()
            .Which.Errors.Should().ContainKey(BillingController.PlanNotSelfServeCode);
        _subscriptions.Verify(s => s.ChangePlanAsync(It.IsAny<BillingCallContext>(), It.IsAny<string>(), It.IsAny<ChangePlanRequest>(),
            It.IsAny<bool>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()), Times.Never);
        _checkout.VerifyNoOtherCalls();
    }

    private void PlanIsForGermany(string code) =>
        _plans.Setup(p => p.GetAsync(It.IsAny<BillingCallContext>(), code, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new BillingPlan(new Plan { Code = code, Eligibility = new Eligibility { Countries = ["DE"] } }, false)));

    private static Account AccountIn(string country) => new()
    {
        Id = "acc_1", PaymentMethodOnFile = true, DefaultPaymentMethodId = "pm_1", BillingAddress = new Address { Country = country },
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangePlan_refuses_a_plan_not_offered_to_the_account(bool preview)
    {
        SubjectFound();
        Subscriptions(Live("sub_1"));
        AccountIs(AccountIn("CH"));
        PlanIsForGermany("german");

        var result = await Controller().ChangePlanAsync(
            new ChangeProjectPlanRequest { TenantGroupId = Group, Plan = "german", Preview = preview }, CancellationToken.None);

        Status(result).Should().Be(403);
        result.Should().BeOfType<ObjectResult>().Which.Value.Should().BeOfType<BaseResponse>()
            .Which.Errors.Should().ContainKey(BillingController.PlanNotEligibleCode);
        _subscriptions.Verify(s => s.ChangePlanAsync(It.IsAny<BillingCallContext>(), It.IsAny<string>(), It.IsAny<ChangePlanRequest>(),
            It.IsAny<bool>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()), Times.Never);
        _checkout.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("DE", "free")]
    [InlineData("CH", "german")]
    public async Task ChangePlan_takes_a_restricted_plan_when_offered_or_already_on_it(string country, string current)
    {
        SubjectFound();
        var live = Live("sub_1");
        live.Plan = current;
        Subscriptions(live);
        AccountIs(AccountIn(country));
        PlanIsForGermany("german");
        ChangeSucceeds();

        var result = await Controller().ChangePlanAsync(
            new ChangeProjectPlanRequest { TenantGroupId = Group, Plan = "german", Option = "annual" }, CancellationToken.None);

        Status(result).Should().Be(200);
        _contexts.Should().ContainSingle();
    }

    [Fact]
    public async Task ChangePlan_answers_billings_refusal_for_an_unknown_plan()
    {
        SubjectFound();
        Subscriptions(Live("sub_1"));
        _plans.Setup(p => p.GetAsync(It.IsAny<BillingCallContext>(), "nope", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Refused<BillingPlan>(HttpStatusCode.NotFound, "not_found"));

        var result = await Controller().ChangePlanAsync(new ChangeProjectPlanRequest { TenantGroupId = Group, Plan = "nope" }, CancellationToken.None);

        Status(result).Should().Be(404);
        _subscriptions.Verify(s => s.ChangePlanAsync(It.IsAny<BillingCallContext>(), It.IsAny<string>(), It.IsAny<ChangePlanRequest>(),
            It.IsAny<bool>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()), Times.Never);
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

    [Fact]
    public async Task ChangePlan_without_a_payment_method_opens_a_checkout_and_changes_nothing()
    {
        SubjectFound();
        Subscriptions(Live("sub_1", version: 4));
        AccountIs(WithoutMethod());
        PreviewBills(2900);
        CreateCheckoutSessionRequest? asked = null;
        _checkout.Setup(c => c.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<CreateCheckoutSessionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<BillingCallContext, CreateCheckoutSessionRequest, CancellationToken>((c, r, _) => { _contexts.Add(c); asked = r; })
            .ReturnsAsync(Ok(Session("chk_1")));

        var result = await Controller().ChangePlanAsync(
            new ChangeProjectPlanRequest { TenantGroupId = Group, Plan = "pro", Option = "yearly" }, CancellationToken.None);

        var body = result.Should().BeOfType<OkObjectResult>().Subject.Value.Should().BeOfType<BillingDriverResponse<ProjectPlanCheckout>>().Subject;
        body.IsSuccess.Should().BeTrue();
        body.Data!.CheckoutUrl.Should().Be("https://os.example.test/billing/checkout/chk_1#k=secret");
        body.Data.SessionId.Should().Be("chk_1");
        body.Data.AmountDueNow.Should().Be(2900);
        asked!.Subject.Should().Be("sbj_1");
        asked.Plan.Should().Be("pro");
        asked.Option.Should().Be("yearly");
        asked.SuccessUrl.Should().Be($"https://os.example.test/app/project/{Group}/subscription-usage").And.Be(asked.CancelUrl);
        _contexts.Should().ContainSingle().Which.IdempotencyKey.Should().Be("os-change-plan-checkout-sub_1-v4-pro-yearly");
        VerifyNotChanged();
    }

    [Fact]
    public async Task ChangePlan_checkout_follows_an_expired_session_with_a_new_one()
    {
        SubjectFound();
        Subscriptions(Live("sub_1", version: 4));
        AccountIs(WithoutMethod());
        PreviewBills(2900);
        _checkout.Setup(c => c.CreateAsync(It.Is<BillingCallContext>(x => x.IdempotencyKey == "os-change-plan-checkout-sub_1-v4-pro-"),
                It.IsAny<CreateCheckoutSessionRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Session("chk_old", CheckoutStatus.Expired)));
        _checkout.Setup(c => c.CreateAsync(It.Is<BillingCallContext>(x => x.IdempotencyKey == "os-change-plan-checkout-sub_1-v4-pro--after-chk_old"),
                It.IsAny<CreateCheckoutSessionRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Session("chk_new")));

        var result = await Controller().ChangePlanAsync(new ChangeProjectPlanRequest { TenantGroupId = Group, Plan = "pro" }, CancellationToken.None);

        result.Should().BeOfType<OkObjectResult>().Subject.Value.Should().BeOfType<BillingDriverResponse<ProjectPlanCheckout>>()
            .Which.Data!.SessionId.Should().Be("chk_new");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a url")]
    public async Task ChangePlan_that_must_be_paid_first_is_refused_without_a_checkout_page(string? template)
    {
        SubjectFound();
        Subscriptions(Live("sub_1"));
        AccountIs(WithoutMethod());
        PreviewBills(2900);

        var result = await Controller(checkoutPage: template).ChangePlanAsync(new ChangeProjectPlanRequest { TenantGroupId = Group, Plan = "pro" }, CancellationToken.None);

        var objectResult = result.Should().BeOfType<ObjectResult>().Subject;
        objectResult.StatusCode.Should().Be(503);
        objectResult.Value.Should().BeOfType<BaseResponse>().Which.Errors.Should().ContainKey(BillingController.CheckoutNotConfiguredCode);
        _checkout.Verify(c => c.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<CreateCheckoutSessionRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        VerifyNotChanged();
    }

    [Fact]
    public async Task ChangePlan_checkout_without_a_link_is_refused()
    {
        SubjectFound();
        Subscriptions(Live("sub_1"));
        AccountIs(WithoutMethod());
        PreviewBills(2900);
        _checkout.Setup(c => c.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<CreateCheckoutSessionRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Session("chk_1", url: null)));

        Status(await Controller().ChangePlanAsync(new ChangeProjectPlanRequest { TenantGroupId = Group, Plan = "pro" }, CancellationToken.None))
            .Should().Be(503);
        VerifyNotChanged();
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(2900, true)]
    public async Task ChangePlan_without_a_payment_method_that_bills_nothing_now_changes_at_once(long amount, bool scheduled)
    {
        SubjectFound();
        Subscriptions(Live("sub_1"));
        AccountIs(WithoutMethod());
        PreviewBills(amount, scheduled);
        ChangeSucceeds();

        var result = await Controller().ChangePlanAsync(new ChangeProjectPlanRequest { TenantGroupId = Group, Plan = "starter-lite" }, CancellationToken.None);

        result.Should().BeOfType<OkObjectResult>().Subject.Value.Should().BeOfType<BillingDriverResponse<TermsChange>>();
        _contexts.Should().ContainSingle().Which.IdempotencyKey.Should().StartWith("os-change-plan-sub_1-");
        _checkout.Verify(c => c.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<CreateCheckoutSessionRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ChangePlan_with_a_payment_method_changes_at_once_without_pricing_first()
    {
        SubjectFound();
        Subscriptions(Live("sub_1"));
        ChangeSucceeds();

        var result = await Controller().ChangePlanAsync(new ChangeProjectPlanRequest { TenantGroupId = Group, Plan = "pro" }, CancellationToken.None);

        result.Should().BeOfType<OkObjectResult>();
        _subscriptions.Verify(s => s.ChangePlanAsync(It.IsAny<BillingCallContext>(), It.IsAny<string>(), It.IsAny<ChangePlanRequest>(),
            true, It.IsAny<long?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ChangePlan_of_an_offline_customer_is_refused_and_left_to_the_operator(bool preview, bool offlineOnSubject)
    {
        if (offlineOnSubject)
        {
            var subject = ProjectSubject();
            subject.CollectionMode = CollectionMode.Offline;
            _subjects.Setup(s => s.GetAsync(It.IsAny<BillingCallContext>(), SubjectRef, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(subject));
        }
        else
        {
            SubjectFound();
            AccountIs(new Account { Id = "acc_1", CollectionMode = CollectionMode.Offline, PaymentMethodOnFile = true, DefaultPaymentMethodId = "pm_1" });
        }
        Subscriptions(Live("sub_1"));

        var result = await Controller().ChangePlanAsync(
            new ChangeProjectPlanRequest { TenantGroupId = Group, Plan = "pro", Preview = preview }, CancellationToken.None);

        Status(result).Should().Be(403);
        result.Should().BeOfType<ObjectResult>().Which.Value.Should().BeOfType<BaseResponse>()
            .Which.Errors.Should().ContainKey(BillingController.PlanChangeOfflineCode);
        _subscriptions.Verify(s => s.ChangePlanAsync(It.IsAny<BillingCallContext>(), It.IsAny<string>(), It.IsAny<ChangePlanRequest>(),
            It.IsAny<bool>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()), Times.Never);
        _checkout.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task An_online_subject_of_an_offline_account_still_changes_its_own_plan()
    {
        var subject = ProjectSubject();
        subject.CollectionMode = CollectionMode.Online;
        _subjects.Setup(s => s.GetAsync(It.IsAny<BillingCallContext>(), SubjectRef, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(subject));
        Subscriptions(Live("sub_1"));
        AccountIs(new Account { Id = "acc_1", CollectionMode = CollectionMode.Offline, PaymentMethodOnFile = true, DefaultPaymentMethodId = "pm_1" });
        ChangeSucceeds();

        (await Controller().ChangePlanAsync(new ChangeProjectPlanRequest { TenantGroupId = Group, Plan = "pro" }, CancellationToken.None))
            .Should().BeOfType<OkObjectResult>();
    }

    [Theory]
    [InlineData(CollectionMode.Offline, true)]
    [InlineData(CollectionMode.Online, false)]
    public async Task ProjectSubscription_says_whether_the_project_pays_offline(CollectionMode accountMode, bool offline)
    {
        SubjectFound();
        Subscriptions(Live("sub_1"));
        AccountIs(new Account { Id = "acc_1", CollectionMode = accountMode });

        var result = await Controller().ProjectSubscriptionAsync(Group, CancellationToken.None);

        result.Should().BeOfType<OkObjectResult>().Subject.Value.Should().BeOfType<BillingDriverResponse<ProjectBillingSubscription>>()
            .Which.Data!.Offline.Should().Be(offline);
    }

    [Fact]
    public async Task ProjectSubscription_without_a_readable_account_is_not_offline()
    {
        SubjectFound();
        Subscriptions(Live("sub_1"));
        _accounts.Setup(a => a.GetAsync(It.IsAny<BillingCallContext>(), "acc_1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Refused<Account>(HttpStatusCode.ServiceUnavailable, "unavailable"));

        var result = await Controller().ProjectSubscriptionAsync(Group, CancellationToken.None);

        result.Should().BeOfType<OkObjectResult>().Subject.Value.Should().BeOfType<BillingDriverResponse<ProjectBillingSubscription>>()
            .Which.Data!.Offline.Should().BeFalse();
    }

    [Fact]
    public async Task ChangePlan_passes_an_account_refusal_through_and_changes_nothing()
    {
        SubjectFound();
        Subscriptions(Live("sub_1"));
        _accounts.Setup(a => a.GetAsync(It.IsAny<BillingCallContext>(), "acc_1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Refused<Account>(HttpStatusCode.ServiceUnavailable, "unavailable"));

        Status(await Controller().ChangePlanAsync(new ChangeProjectPlanRequest { TenantGroupId = Group, Plan = "pro" }, CancellationToken.None))
            .Should().Be(503);
        VerifyNotChanged();
    }

    [Theory]
    [InlineData(nameof(BillingController.PlansAsync), "blocks-billing::catalog::read", null, false)]
    [InlineData(nameof(BillingController.PlanPreviewsAsync), "blocks-billing::catalog::read", null, false)]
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
        var response = Ok(new ProjectBillingSubscription(ProjectSubject(), [Live("sub_1")], false));

        var json = JsonSerializer.Serialize<object>(response, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        json.Should().Contain("\"sbj_1\"").And.Contain("\"sub_1\"");
    }

    private static int? Status(IActionResult result) => (result as ObjectResult)?.StatusCode;
}
