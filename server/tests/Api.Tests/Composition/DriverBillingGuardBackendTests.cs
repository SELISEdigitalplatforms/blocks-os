using System.Net;
using Api.Composition.BillingGuard;
using Billing.Core.Catalog;
using Billing.Core.Usage;
using BillingDriver;
using Blocks.Billing;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Api.Tests.Composition;

/// <summary>The guard's call to the billing driver: subject and scope as billing knows the project, the decision copied.</summary>
public sealed class DriverBillingGuardBackendTests
{
    private const string _group = "4F2A9C0D1E2B3C4D5E6F708192A3B4C5";
    private const string _lower = "4f2a9c0d1e2b3c4d5e6f708192a3b4c5";

    private readonly Mock<IBillingDriverService> _billing = new();
    private readonly Mock<IBillingGuard> _guard = new();
    private BillingCallContext? _context;
    private GuardCheck? _check;

    public DriverBillingGuardBackendTests() => _billing.SetupGet(b => b.Guard).Returns(_guard.Object);

    private DriverBillingGuardBackend Backend(bool registered = true)
    {
        var services = new ServiceCollection();
        if (registered) services.AddScoped(_ => _billing.Object);
        return new DriverBillingGuardBackend(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Billing:Workspace"] = "live" }).Build());
    }

    private void Answers(BillingDriverResponse<GuardDecision> response) =>
        _guard.Setup(g => g.CheckAsync(It.IsAny<BillingCallContext>(), It.IsAny<GuardCheck>(), It.IsAny<CancellationToken>()))
            .Callback((BillingCallContext c, GuardCheck r, CancellationToken _) => (_context, _check) = (c, r))
            .ReturnsAsync(response);

    [Fact]
    public async Task AsksForTheProjectsSubjectAndScopeAndCopiesTheDecisionAsync()
    {
        var decision = new GuardDecision(false, GuardDecisionReasons.PlanLimit, "os.environment.create", "Limit reached.", "environments",
            2, 2, 1, "starter", "Starter", "ACTIVE", "growth");
        Answers(new BillingDriverResponse<GuardDecision> { IsSuccess = true, StatusCode = HttpStatusCode.OK, Data = decision });

        var answer = await Backend().CheckAsync(new BillingGuardRequest(_group, "os.environment.create", 1, 4, "D" + _group), default);

        _check.Should().Be(new GuardCheck("ext:" + _lower, "os.environment.create", 1, 4, "d" + _lower));
        _context!.Workspace.Should().Be("live");
        answer.Decision.Should().Be(new BillingGuardDecision(false, "plan_limit", "os.environment.create", "environments", 2, 2, 1,
            "starter", "Starter", "ACTIVE", "Limit reached.", "growth"));
    }

    [Fact]
    public async Task ADriverRefusalIsAFailureAsync()
    {
        Answers(new BillingDriverResponse<GuardDecision> { IsSuccess = false, StatusCode = HttpStatusCode.InternalServerError, Error = "internal_error" });

        var answer = await Backend().CheckAsync(new BillingGuardRequest(_group, "os.ai.use", 1, null, null), default);

        answer.Decision.Should().BeNull();
        answer.Failure.Should().Contain("500").And.Contain("internal_error");
        _check!.ScopeId.Should().BeNull();
    }

    [Fact]
    public async Task NoDriverIsAFailureAsync()
    {
        var answer = await Backend(registered: false).CheckAsync(new BillingGuardRequest(_group, "os.ai.use", 1, null, null), default);

        answer.Decision.Should().BeNull();
        answer.Failure.Should().Contain("not registered");
    }

    private readonly Mock<IBillingPlans> _plans = new();
    private readonly Mock<IBillingUsage> _usage = new();

    private static BillingDriverResponse<T> Ok<T>(T data) => new() { IsSuccess = true, StatusCode = HttpStatusCode.OK, Data = data };

    private void DefaultPlanAllows(FeatureValueSpec value, string reason = GuardDecisionReasons.Allowed)
    {
        Answers(Ok(new GuardDecision(true, reason, "os.environment.create", "", reason == GuardDecisionReasons.NoRule ? null : "environments")));
        var catalog = new Mock<IBillingCatalog>();
        catalog.SetupGet(c => c.Plans).Returns(_plans.Object);
        _billing.SetupGet(b => b.Catalog).Returns(catalog.Object);
        _plans.Setup(p => p.ListAsync(It.IsAny<BillingCallContext>(), It.IsAny<CatalogListQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new BillingList<BillingPlan>(
                [new(new Plan { Code = "growth", ActiveVersion = 1 }, false), new(new Plan { Code = "free", Name = "Free", ActiveVersion = 2 }, true)], null)));
        _plans.Setup(p => p.GetVersionAsync(It.IsAny<BillingCallContext>(), "free", 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new PlanVersion { Entitlements = [new EntitlementSpec { Feature = "environments", Value = value }] }));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public async Task ANewProjectIsHeldToTheDefaultPlansLimitAsync(int environments, bool allowed)
    {
        DefaultPlanAllows(new FeatureValueSpec { Number = 1 });

        var answer = await Backend().CheckNewProjectAsync("os.environment.create", environments, default);

        answer.Decision!.Allowed.Should().Be(allowed);
        if (!allowed) answer.Decision.Message.Should().Contain("Free plan, which allows 1 environment.");
    }

    [Fact]
    public async Task AnUnlimitedDefaultPlanOrNoRuleAllowsANewProjectAsync()
    {
        DefaultPlanAllows(new FeatureValueSpec { Unlimited = true });
        (await Backend().CheckNewProjectAsync("os.environment.create", 9, default)).Decision!.Allowed.Should().BeTrue();

        DefaultPlanAllows(new FeatureValueSpec { Number = 1 }, GuardDecisionReasons.NoRule);
        (await Backend().CheckNewProjectAsync("os.environment.create", 9, default)).Decision!.Allowed.Should().BeTrue();
    }

    [Fact]
    public async Task AiUseIsSentAsTheMeterCountsItAsync()
    {
        UsageIngestRequest? sent = null;
        _billing.SetupGet(b => b.Usage).Returns(_usage.Object);
        _usage.Setup(u => u.IngestAsync(It.IsAny<BillingCallContext>(), It.IsAny<UsageIngestRequest>(), It.IsAny<CancellationToken>()))
            .Callback((BillingCallContext _, UsageIngestRequest r, CancellationToken _) => sent = r)
            .ReturnsAsync(Ok(new IngestResult(1, 0, 0, 0, [])));

        (await Backend().ReportAiUseAsync(new BillingAiUsage("e-1", _group, "D" + _group, 3, "test"), default)).Should().BeNull();

        var used = sent!.Events!.Single()!;
        (used.EventId, used.Code, used.Subject, used.Scope).Should().Be(("e-1", "ai.completion", "ext:" + _lower, "d" + _lower));
        used.Properties!["credits"].GetInt32().Should().Be(3);
        used.Properties["model"].GetString().Should().NotBeNullOrEmpty();
    }
}
