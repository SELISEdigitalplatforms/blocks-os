using System.Net;
using Billing.Core.Accounts;
using Billing.Core.Subjects;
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

    public ProjectBillingAdapterTests()
    {
        _billing.SetupGet(b => b.Accounts).Returns(_accounts.Object);
        _billing.SetupGet(b => b.Subjects).Returns(_subjects.Object);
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

    private void AccountExists() =>
        _accounts.Setup(a => a.GetByExternalIdAsync(It.IsAny<BillingCallContext>(), "project-" + Lower, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new Account { Id = "acc_1", ExternalId = "project-" + Lower }));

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

    [Fact]
    public async Task Without_an_owner_email_no_account_and_no_subject_are_created()
    {
        NoAccount();

        await Adapter().ProjectConfiguredAsync(Project(ownerEmail: null));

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
}
