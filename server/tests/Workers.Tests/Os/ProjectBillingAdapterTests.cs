using System.Net;
using Billing.Core.Accounts;
using Billing.Core.Catalog;
using Billing.Core.Subjects;
using Billing.Core.Subscriptions;
using Billing.Core.Subscriptions.Lifecycle;
using TermsChange = BillingDriver.TermsChange;
using BillingDriver;
using FluentAssertions;
using Identifier.DomainService.Projects;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Os.Worker;

namespace Workers.Tests.OsHost;

/// <summary>The project setup's billing hook over a stub driver.</summary>
public sealed class ProjectBillingAdapterTests
{
    private const string Group = "4F2A9C0D1E2B3C4D5E6F708192A3B4C5";
    private const string Lower = "4f2a9c0d1e2b3c4d5e6f708192a3b4c5";

    private readonly Mock<IBillingDriverService> _billing = new();
    private readonly Mock<IBillingAccounts> _accounts = new();
    private readonly Mock<IBillingSubjects> _subjects = new();
    private readonly Mock<IBillingCatalog> _catalog = new();
    private readonly Mock<IBillingPlans> _plans = new();
    private readonly Mock<IBillingSubscriptions> _subscriptions = new();

    public ProjectBillingAdapterTests()
    {
        _billing.SetupGet(b => b.Accounts).Returns(_accounts.Object);
        _billing.SetupGet(b => b.Subjects).Returns(_subjects.Object);
        _billing.SetupGet(b => b.Catalog).Returns(_catalog.Object);
        _billing.SetupGet(b => b.Subscriptions).Returns(_subscriptions.Object);
        _catalog.SetupGet(c => c.Plans).Returns(_plans.Object);
    }

    private ProjectBillingAdapter Adapter(bool registered = true)
    {
        var services = new ServiceCollection();
        if (registered) services.AddScoped(_ => _billing.Object);
        return new ProjectBillingAdapter(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Billing:Workspace"] = "live" }).Build(),
            NullLogger<ProjectBillingAdapter>.Instance);
    }

    private static ProjectBillingInfo Project(string? ownerEmail = "owner@example.com", params ProjectBillingEnvironment[] environments) =>
        new(Group, "My Project", "user-1", ownerEmail,
            environments.Length > 0 ? environments : [new("D" + Lower, "dev"), new("P" + Lower, "prod")]);

    private static BillingDriverResponse<T> Ok<T>(T data, HttpStatusCode status = HttpStatusCode.OK) => new() { IsSuccess = true, Data = data, StatusCode = status };

    private static BillingDriverResponse<T> Refused<T>(HttpStatusCode status, string error = "refused") =>
        new() { IsSuccess = false, StatusCode = status, Error = error };

    private void NoAccount() =>
        _accounts.Setup(a => a.GetByExternalIdAsync(It.IsAny<BillingCallContext>(), "project-" + Lower, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Refused<Account>(HttpStatusCode.NotFound, "not_found"));

    private void AccountExists(Account? account = null) =>
        _accounts.Setup(a => a.GetByExternalIdAsync(It.IsAny<BillingCallContext>(), "project-" + Lower, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(account ?? new Account { Id = "acc_1", ExternalId = "project-" + Lower }));

    private void NoSubject() =>
        _subjects.Setup(s => s.GetAsync(It.IsAny<BillingCallContext>(), "ext:" + Lower, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Refused<Subject>(HttpStatusCode.NotFound, "not_found"));

    [Fact]
    public async Task A_new_project_gets_an_account_with_its_owner_and_a_subject_with_a_scope_per_environment()
    {
        NoAccount();
        NoSubject();
        Account? account = null;
        BillingCallContext? accountContext = null;
        _accounts.Setup(a => a.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<Account>(), It.IsAny<CancellationToken>()))
            .Callback<BillingCallContext, Account, CancellationToken>((c, a, _) => (accountContext, account) = (c, a))
            .ReturnsAsync((BillingCallContext _, Account a, CancellationToken _) => { a.Id = "acc_1"; return Ok(a, HttpStatusCode.Created); });
        Subject? subject = null;
        bool? autoSubscribe = null;
        BillingCallContext? subjectContext = null;
        _subjects.Setup(s => s.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<Subject>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Callback<BillingCallContext, Subject, bool, CancellationToken>((c, s, auto, _) => (subjectContext, subject, autoSubscribe) = (c, s, auto))
            .ReturnsAsync((BillingCallContext _, Subject s, bool _, CancellationToken _) => Ok(new SubjectCreated(s, ["sub_1"], []), HttpStatusCode.Created));

        await Adapter().ProjectConfiguredAsync(Project());

        account!.ExternalId.Should().Be("project-" + Lower);
        account.Name.Should().Be("My Project");
        account.BillingEmail.Should().Be("owner@example.com");
        account.CollectionMode.Should().Be(CollectionMode.Offline);
        account.Members.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { IdentityId = "user-1", Email = "owner@example.com", Role = AccountRole.Owner });
        accountContext!.Workspace.Should().Be("live");
        accountContext.IdempotencyKey.Should().Be("os-account-project-" + Lower);

        subject!.ExternalId.Should().Be(Lower);
        subject.AccountId.Should().Be("acc_1");
        subject.Name.Should().Be("My Project");
        subject.Scopes.Select(s => (s.ScopeId, s.Label, s.Kind)).Should().Equal(
            ("d" + Lower, "dev", ScopeKind.NonProduction),
            ("p" + Lower, "prod", ScopeKind.Production));
        autoSubscribe.Should().BeTrue();
        subjectContext!.IdempotencyKey.Should().Be("os-subject-" + Lower);
    }

    [Fact]
    public async Task An_added_environment_adds_its_scope_to_the_existing_subject()
    {
        AccountExists();
        var existing = new Subject { Id = "sbj_1", ExternalId = Lower, Scopes = [new Scope { ScopeId = "d" + Lower, Label = "dev" }] };
        _subjects.Setup(s => s.GetAsync(It.IsAny<BillingCallContext>(), "ext:" + Lower, It.IsAny<CancellationToken>())).ReturnsAsync(Ok(existing));
        _subjects.Setup(s => s.AddScopeAsync(It.IsAny<BillingCallContext>(), "sbj_1", It.IsAny<Scope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(existing));

        await Adapter().ProjectConfiguredAsync(Project());

        _accounts.Verify(a => a.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<Account>(), It.IsAny<CancellationToken>()), Times.Never);
        _subjects.Verify(s => s.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<Subject>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
        _subjects.Verify(s => s.AddScopeAsync(
            It.Is<BillingCallContext>(c => c.IdempotencyKey == "os-scope-p" + Lower),
            "sbj_1",
            It.Is<Scope>(x => x.ScopeId == "p" + Lower && x.Kind == ScopeKind.Production),
            It.IsAny<CancellationToken>()), Times.Once);
        _subjects.Verify(s => s.AddScopeAsync(It.IsAny<BillingCallContext>(), It.IsAny<string>(), It.IsAny<Scope>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Already_existing_account_and_subject_from_a_concurrent_run_are_read_again()
    {
        _accounts.SetupSequence(a => a.GetByExternalIdAsync(It.IsAny<BillingCallContext>(), "project-" + Lower, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Refused<Account>(HttpStatusCode.NotFound, "not_found"))
            .ReturnsAsync(Ok(new Account { Id = "acc_1" }));
        _accounts.Setup(a => a.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<Account>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Refused<Account>(HttpStatusCode.Conflict, "already_exists"));
        var stored = new Subject { Id = "sbj_1", ExternalId = Lower, Scopes = [new Scope { ScopeId = "d" + Lower }, new Scope { ScopeId = "p" + Lower }] };
        _subjects.SetupSequence(s => s.GetAsync(It.IsAny<BillingCallContext>(), "ext:" + Lower, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Refused<Subject>(HttpStatusCode.NotFound, "not_found"))
            .ReturnsAsync(Ok(stored));
        _subjects.Setup(s => s.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<Subject>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Refused<SubjectCreated>(HttpStatusCode.Conflict, "already_exists"));

        var act = () => Adapter().ProjectConfiguredAsync(Project());

        await act.Should().NotThrowAsync();
        _subjects.Verify(s => s.GetAsync(It.IsAny<BillingCallContext>(), "ext:" + Lower, It.IsAny<CancellationToken>()), Times.Exactly(2));
        _subjects.Verify(s => s.AddScopeAsync(It.IsAny<BillingCallContext>(), It.IsAny<string>(), It.IsAny<Scope>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_scope_conflict_is_tolerated()
    {
        AccountExists();
        _subjects.Setup(s => s.GetAsync(It.IsAny<BillingCallContext>(), "ext:" + Lower, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new Subject { Id = "sbj_1" }));
        _subjects.Setup(s => s.AddScopeAsync(It.IsAny<BillingCallContext>(), "sbj_1", It.IsAny<Scope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Refused<Subject>(HttpStatusCode.Conflict, "already_exists"));

        var act = () => Adapter().ProjectConfiguredAsync(Project());

        await act.Should().NotThrowAsync();
        _subjects.Verify(s => s.AddScopeAsync(It.IsAny<BillingCallContext>(), "sbj_1", It.IsAny<Scope>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    /// <summary>The owner is their user id (OS's source of truth): without an e-mail the account is still created, with no billing e-mail.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Without_an_owner_email_the_account_is_created_on_the_owners_user_id(string? ownerEmail)
    {
        NoAccount();
        NoSubject();
        Account? account = null;
        _accounts.Setup(a => a.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<Account>(), It.IsAny<CancellationToken>()))
            .Callback<BillingCallContext, Account, CancellationToken>((_, a, _) => account = a)
            .ReturnsAsync((BillingCallContext _, Account a, CancellationToken _) => { a.Id = "acc_1"; return Ok(a, HttpStatusCode.Created); });
        _subjects.Setup(s => s.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<Subject>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((BillingCallContext _, Subject s, bool _, CancellationToken _) => Ok(new SubjectCreated(s, ["sub_1"], []), HttpStatusCode.Created));

        await Adapter().ProjectConfiguredAsync(Project(ownerEmail: ownerEmail));

        account!.BillingEmail.Should().BeNull();
        account.Members.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { IdentityId = "user-1", Email = string.Empty, Role = AccountRole.Owner });
        _subjects.Verify(s => s.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<Subject>(), true, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Without_an_owner_no_account_and_no_subject_are_created()
    {
        NoAccount();

        await Adapter().ProjectConfiguredAsync(new ProjectBillingInfo(Group, "My Project", null, "owner@example.com", [new("D" + Lower, "dev")]));

        _accounts.Verify(a => a.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<Account>(), It.IsAny<CancellationToken>()), Times.Never);
        _subjects.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task A_billing_exception_is_swallowed()
    {
        _accounts.Setup(a => a.GetByExternalIdAsync(It.IsAny<BillingCallContext>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("mongo down"));

        var act = () => Adapter().ProjectConfiguredAsync(Project());

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task A_billing_refusal_is_swallowed()
    {
        _accounts.Setup(a => a.GetByExternalIdAsync(It.IsAny<BillingCallContext>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Refused<Account>(HttpStatusCode.ServiceUnavailable, "unavailable"));

        await Adapter().ProjectConfiguredAsync(Project());

        _accounts.Verify(a => a.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<Account>(), It.IsAny<CancellationToken>()), Times.Never);
        _subjects.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Without_the_driver_registered_nothing_happens()
    {
        var act = () => Adapter(registered: false).ProjectConfiguredAsync(Project());

        await act.Should().NotThrowAsync();
    }

    // ---- the plan chosen at creation ----

    private void NewSubjectAutoSubscribed()
    {
        AccountExists();
        NoSubject();
        _subjects.Setup(s => s.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<Subject>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((BillingCallContext _, Subject s, bool _, CancellationToken _) =>
            {
                s.Id = "sbj_1";
                return Ok(new SubjectCreated(s, ["sub_free"], []), HttpStatusCode.Created);
            });
    }

    private void PlanIs(string code, PlanType type = PlanType.Standard, PlanStatus status = PlanStatus.Active, bool isDefault = false) =>
        _plans.Setup(p => p.GetAsync(It.IsAny<BillingCallContext>(), code, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new BillingPlan(
                new Plan { Code = code, ProductLine = "platform", Type = type, Status = status, ActiveVersion = 1 }, isDefault)));

    private void SubscribedTo(params Subscription[] subscriptions) =>
        _subscriptions.Setup(s => s.ListAsync(It.IsAny<BillingCallContext>(), It.Is<SubscriptionListQuery>(q => q.Subject == "sbj_1"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new BillingList<Subscription>(subscriptions, null)));

    private static Account WithMethod() => new() { Id = "acc_1", PaymentMethodOnFile = true, DefaultPaymentMethodId = "pm_1" };

    private static Subscription FreeSubscription() =>
        new() { Id = "sub_free", ProductLine = "platform", Plan = "free", Status = SubscriptionStatus.Active };

    private void VerifyNoPlanChange() =>
        _subscriptions.Verify(s => s.ChangePlanAsync(
            It.IsAny<BillingCallContext>(), It.IsAny<string>(), It.IsAny<ChangePlanRequest>(), It.IsAny<bool>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()), Times.Never);

    [Fact]
    public async Task A_chosen_plan_replaces_the_default_plan_of_its_product_line_at_once()
    {
        NewSubjectAutoSubscribed();
        AccountExists(WithMethod());
        PlanIs("starter");
        SubscribedTo(FreeSubscription());
        BillingCallContext? context = null;
        ChangePlanRequest? change = null;
        _subscriptions.Setup(s => s.ChangePlanAsync(
                It.IsAny<BillingCallContext>(), "sub_free", It.IsAny<ChangePlanRequest>(), false, null, It.IsAny<CancellationToken>()))
            .Callback<BillingCallContext, string, ChangePlanRequest, bool, long?, CancellationToken>((c, _, r, _, _, _) => (context, change) = (c, r))
            .ReturnsAsync(Ok<TermsChange>(null!));

        await Adapter().ProjectConfiguredAsync(Project() with { PlanCode = "starter" });

        _subjects.Verify(s => s.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<Subject>(), true, It.IsAny<CancellationToken>()), Times.Once);
        change!.Plan.Should().Be("starter");
        change.Timing.Should().Be(ChangeTiming.Immediate);
        context!.IdempotencyKey.Should().Be("os-subscription-" + Lower + "-starter");
        context.Workspace.Should().Be("live");
    }

    private void ChangePrices(long charge, long credit = 0) =>
        _subscriptions.Setup(s => s.ChangePlanAsync(
                It.IsAny<BillingCallContext>(), "sub_free", It.IsAny<ChangePlanRequest>(), true, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new TermsChange(
                FreeSubscription(),
                [new BillingIntent { Kind = IntentKind.Adjustment, Currency = "CHF", Lines = [new IntentLine { Charge = "base", Amount = charge }] },
                 new BillingIntent { Kind = IntentKind.CreditNote, Currency = "CHF", Lines = [new IntentLine { Charge = "base", Amount = -credit }] }],
                null, null, [])));

    private void VerifyChanged(Times times) =>
        _subscriptions.Verify(s => s.ChangePlanAsync(
            It.IsAny<BillingCallContext>(), It.IsAny<string>(), It.IsAny<ChangePlanRequest>(), false, It.IsAny<long?>(), It.IsAny<CancellationToken>()), times);

    [Theory]
    [InlineData(2900, 0)]
    [InlineData(2900, 2900)]
    public async Task A_chosen_plan_that_must_be_paid_waits_for_the_owners_checkout(long charge, long credit)
    {
        NewSubjectAutoSubscribed();
        PlanIs("starter");
        SubscribedTo(FreeSubscription());
        ChangePrices(charge, credit);

        await Adapter().ProjectConfiguredAsync(Project() with { PlanCode = "starter" });

        VerifyChanged(Times.Never());
    }

    [Fact]
    public async Task A_chosen_plan_that_bills_nothing_now_starts_at_once()
    {
        NewSubjectAutoSubscribed();
        PlanIs("starter");
        SubscribedTo(FreeSubscription());
        ChangePrices(0);

        await Adapter().ProjectConfiguredAsync(Project() with { PlanCode = "starter" });

        VerifyChanged(Times.Once());
    }

    [Fact]
    public async Task A_chosen_plan_an_invoiced_account_must_pay_waits()
    {
        NewSubjectAutoSubscribed();
        AccountExists(new Account { Id = "acc_1", CollectionMode = CollectionMode.Offline, PaymentMethodOnFile = true, DefaultPaymentMethodId = "pm_1" });
        PlanIs("starter");
        SubscribedTo(FreeSubscription());
        ChangePrices(2900);

        await Adapter().ProjectConfiguredAsync(Project() with { PlanCode = "starter" });

        VerifyChanged(Times.Never());
    }

    [Fact]
    public async Task A_new_projects_chosen_paid_plan_waits_for_the_billing_team()
    {
        NewSubjectAutoSubscribed();
        NoAccount();
        _accounts.Setup(a => a.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<Account>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((BillingCallContext _, Account a, CancellationToken _) => { a.Id = "acc_1"; return Ok(a, HttpStatusCode.Created); });
        PlanIs("starter");
        SubscribedTo(FreeSubscription());
        ChangePrices(2900);

        await Adapter().ProjectConfiguredAsync(Project() with { PlanCode = "starter" });

        VerifyChanged(Times.Never());
    }

    [Fact]
    public async Task A_paid_plan_in_a_line_without_a_subscription_is_not_started_unpaid()
    {
        NewSubjectAutoSubscribed();
        PlanIs("starter");
        SubscribedTo();

        await Adapter().ProjectConfiguredAsync(Project() with { PlanCode = "starter" });

        _subscriptions.Verify(s => s.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<CreateSubscriptionRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_chosen_plan_in_a_line_without_a_subscription_is_subscribed_on_its_first_option()
    {
        NewSubjectAutoSubscribed();
        AccountExists(WithMethod());
        PlanIs("starter");
        SubscribedTo();
        _plans.Setup(p => p.GetVersionAsync(It.IsAny<BillingCallContext>(), "starter", 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new PlanVersion { Plan = "starter", Number = 1, Options = [new PlanOption { Alias = "monthly" }, new PlanOption { Alias = "yearly" }] }));
        BillingCallContext? context = null;
        CreateSubscriptionRequest? request = null;
        _subscriptions.Setup(s => s.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<CreateSubscriptionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<BillingCallContext, CreateSubscriptionRequest, CancellationToken>((c, r, _) => (context, request) = (c, r))
            .ReturnsAsync(Ok<SubscriptionCreated>(null!, HttpStatusCode.Created));

        await Adapter().ProjectConfiguredAsync(Project() with { PlanCode = "starter" });

        request.Should().BeEquivalentTo(new { Subject = "sbj_1", Plan = "starter", Version = 1, Option = "monthly" }, o => o.ExcludingMissingMembers());
        context!.IdempotencyKey.Should().Be("os-subscription-" + Lower);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("Not A Code!")]
    public async Task A_blank_or_malformed_plan_keeps_the_default_plan(string? planCode)
    {
        NewSubjectAutoSubscribed();

        await Adapter().ProjectConfiguredAsync(Project() with { PlanCode = planCode });

        _subjects.Verify(s => s.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<Subject>(), true, It.IsAny<CancellationToken>()), Times.Once);
        _plans.VerifyNoOtherCalls();
        _subscriptions.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task The_default_plan_chosen_changes_nothing()
    {
        NewSubjectAutoSubscribed();
        PlanIs("free", PlanType.Free, isDefault: true);
        SubscribedTo(FreeSubscription());

        await Adapter().ProjectConfiguredAsync(Project() with { PlanCode = "free" });

        VerifyNoPlanChange();
    }

    [Theory]
    [InlineData(PlanType.Custom, PlanStatus.Active)]
    [InlineData(PlanType.Standard, PlanStatus.Archived)]
    public async Task A_custom_or_inactive_plan_is_not_started(PlanType type, PlanStatus status)
    {
        NewSubjectAutoSubscribed();
        PlanIs("enterprise", type, status);
        SubscribedTo(FreeSubscription());

        await Adapter().ProjectConfiguredAsync(Project() with { PlanCode = "enterprise" });

        VerifyNoPlanChange();
        _subscriptions.Verify(s => s.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<CreateSubscriptionRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_plan_not_offered_to_the_account_is_not_started()
    {
        NewSubjectAutoSubscribed();
        AccountExists(WithMethod());
        _plans.Setup(p => p.GetAsync(It.IsAny<BillingCallContext>(), "partner", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new BillingPlan(new Plan
            {
                Code = "partner", ProductLine = "platform", Status = PlanStatus.Active, ActiveVersion = 1,
                Eligibility = new Eligibility { AccountProperties = { ["segment"] = ["partner"] } },
            }, false)));
        SubscribedTo(FreeSubscription());

        await Adapter().ProjectConfiguredAsync(Project() with { PlanCode = "partner" });

        VerifyNoPlanChange();
        _subscriptions.Verify(s => s.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<CreateSubscriptionRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task An_unknown_plan_falls_back_to_the_default_plan()
    {
        NewSubjectAutoSubscribed();
        _plans.Setup(p => p.GetAsync(It.IsAny<BillingCallContext>(), "nope", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Refused<BillingPlan>(HttpStatusCode.NotFound, "not_found"));

        var act = () => Adapter().ProjectConfiguredAsync(Project() with { PlanCode = "nope" });

        await act.Should().NotThrowAsync();
        _subscriptions.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task A_refused_plan_change_leaves_the_default_plan_and_does_not_throw()
    {
        NewSubjectAutoSubscribed();
        AccountExists(WithMethod());
        PlanIs("growth");
        SubscribedTo(FreeSubscription());
        _subscriptions.Setup(s => s.ChangePlanAsync(
                It.IsAny<BillingCallContext>(), "sub_free", It.IsAny<ChangePlanRequest>(), false, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Refused<TermsChange>(HttpStatusCode.BadRequest, "not_billing"));

        var act = () => Adapter().ProjectConfiguredAsync(Project() with { PlanCode = "growth" });

        await act.Should().NotThrowAsync();
        _subscriptions.Verify(s => s.ChangePlanAsync(
            It.IsAny<BillingCallContext>(), "sub_free", It.IsAny<ChangePlanRequest>(), false, null, It.IsAny<CancellationToken>()), Times.Once);
        _subscriptions.Verify(s => s.CreateAsync(It.IsAny<BillingCallContext>(), It.IsAny<CreateSubscriptionRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task An_existing_subject_ignores_the_chosen_plan()
    {
        AccountExists();
        _subjects.Setup(s => s.GetAsync(It.IsAny<BillingCallContext>(), "ext:" + Lower, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new Subject { Id = "sbj_1", Scopes = [new Scope { ScopeId = "d" + Lower }, new Scope { ScopeId = "p" + Lower }] }));

        await Adapter().ProjectConfiguredAsync(Project() with { PlanCode = "starter" });

        _plans.VerifyNoOtherCalls();
        _subscriptions.VerifyNoOtherCalls();
    }
}
