using System.Text.Json;
using Blocks.Billing;
using Blocks.Genesis;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Moq;

namespace Shared.Tests.Billing;

/// <summary>
/// The billing guard helper: billing's denial denies, everything else proceeds (fail open) with a warning, and nothing
/// waits for billing longer than the timeout.
/// </summary>
public sealed class BillingGuardClientTests
{
    private readonly RecordingLogger<BillingGuardClient> _logger = new();
    private readonly Mock<IBillingGuardBackend> _backend = new(MockBehavior.Strict);
    private BillingGuardRequest? _sent;

    internal static BillingGuardDecision Denied(string operation = BillingOperations.EnvironmentCreate) => new(
        Allowed: false, Reason: "plan_limit", Operation: operation, Feature: "environments", Limit: 2, Used: 2, Requested: 1,
        Plan: "starter", PlanName: "Starter", SubscriptionStatus: "ACTIVE",
        Message: "Your plan (Starter) allows 2 environments; this project has 2.", UpgradeHint: "growth");

    internal static BillingGuardDecision Allowed(string operation = BillingOperations.EnvironmentCreate) =>
        new(Allowed: true, Reason: "allowed", Operation: operation, Message: "Allowed.");

    private BillingGuardClient Client(ITenants? tenants = null, bool withBackend = true) =>
        new(_logger, withBackend ? _backend.Object : null, tenants);

    private void Answers(BillingGuardAnswer answer) =>
        _backend.Setup(b => b.CheckAsync(It.IsAny<BillingGuardRequest>(), It.IsAny<CancellationToken>()))
            .Callback((BillingGuardRequest r, CancellationToken _) => _sent = r)
            .ReturnsAsync(answer);

    private IEnumerable<string> Warnings => _logger.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message);

    [Fact]
    public async Task AllowedProceedsWithBillingsDecisionAndNoWarning()
    {
        Answers(BillingGuardAnswer.Decided(Allowed()));

        var outcome = await Client().CheckAsync("GROUP-1", BillingOperations.EnvironmentCreate, quantity: 2, current: 5, scopeId: "Dgroup-1");

        outcome.IsAllowed.Should().BeTrue();
        outcome.Decision!.Reason.Should().Be("allowed");
        _sent.Should().Be(new BillingGuardRequest("GROUP-1", BillingOperations.EnvironmentCreate, 2, 5, "Dgroup-1"));
        Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task DeniedDeniesWithBillingsDecision()
    {
        Answers(BillingGuardAnswer.Decided(Denied()));

        var outcome = await Client().CheckAsync("group-1", BillingOperations.EnvironmentCreate);

        outcome.IsDenied.Should().BeTrue();
        outcome.Decision.Should().Be(Denied());
    }

    [Fact]
    public async Task DeniedDecisionMakesThe403RefusalBody()
    {
        var result = BillingRefusalResponse.Forbidden(Denied());

        result.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        var json = JsonSerializer.Serialize(result.Value, result.Value!.GetType(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var body = JsonDocument.Parse(json);
        var root = body.RootElement;
        root.GetProperty("isSuccess").GetBoolean().Should().BeFalse();
        root.GetProperty("errors").GetProperty("billing").GetString().Should().Be("Your plan (Starter) allows 2 environments; this project has 2.");
        var billing = root.GetProperty("billing");
        billing.GetProperty("code").GetString().Should().Be("billing_denied");
        billing.GetProperty("reason").GetString().Should().Be("plan_limit");
        billing.GetProperty("operation").GetString().Should().Be("os.environment.create");
        billing.GetProperty("feature").GetString().Should().Be("environments");
        billing.GetProperty("limit").GetDecimal().Should().Be(2);
        billing.GetProperty("used").GetDecimal().Should().Be(2);
        billing.GetProperty("requested").GetDecimal().Should().Be(1);
        billing.GetProperty("plan").GetString().Should().Be("starter");
        billing.GetProperty("upgradeHint").GetString().Should().Be("growth");
    }

    [Fact]
    public void RefusalWithoutMessageSaysSomethingUseful()
    {
        var refusal = BillingRefusalResponse.From(Denied() with { Message = "" });

        refusal.Errors[BillingRefusalResponse.ErrorKey].Should().Contain("os.environment.create");
    }

    [Fact]
    public async Task DriverErrorProceedsAndLogsOneWarning()
    {
        Answers(BillingGuardAnswer.Failed("billing answered 500 internal_error"));

        var outcome = await Client().CheckAsync("group-1", BillingOperations.AiUse);

        outcome.IsAllowed.Should().BeTrue();
        outcome.Decision.Should().BeNull();
        Warnings.Should().ContainSingle().Which.Should().Contain("os.ai.use").And.Contain("group-1").And.Contain("500");
    }

    [Fact]
    public async Task DriverExceptionProceedsAndLogsOneWarning()
    {
        _backend.Setup(b => b.CheckAsync(It.IsAny<BillingGuardRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("mongo is down"));

        var outcome = await Client().CheckAsync("group-1", BillingOperations.AiUse);

        outcome.IsAllowed.Should().BeTrue();
        Warnings.Should().ContainSingle().Which.Should().Contain("os.ai.use").And.Contain("group-1");
    }

    [Fact]
    public async Task NotConfiguredProceedsAndWarnsOnlyOnce()
    {
        var client = Client(withBackend: false);

        (await client.CheckAsync("group-1", BillingOperations.AiUse)).IsAllowed.Should().BeTrue();
        (await client.CheckAsync("group-2", BillingOperations.EnvironmentCreate)).IsAllowed.Should().BeTrue();

        Warnings.Should().ContainSingle().Which.Should().Contain("not configured");
    }

    [Fact]
    public async Task TimeoutProceedsEvenWhenTheBackendIgnoresItsToken()
    {
        var never = new TaskCompletionSource<BillingGuardAnswer>();
        _backend.Setup(b => b.CheckAsync(It.IsAny<BillingGuardRequest>(), It.IsAny<CancellationToken>())).Returns(never.Task);
        var client = Client();
        client.Timeout = TimeSpan.FromMilliseconds(50);

        var started = DateTime.UtcNow;
        var outcome = await client.CheckAsync("group-1", BillingOperations.AiUse);

        outcome.IsAllowed.Should().BeTrue();
        (DateTime.UtcNow - started).Should().BeLessThan(TimeSpan.FromSeconds(5));
        Warnings.Should().ContainSingle().Which.Should().Contain("no answer within");
    }

    [Fact]
    public async Task TimeoutProceedsWhenTheBackendHonoursItsToken()
    {
        _backend.Setup(b => b.CheckAsync(It.IsAny<BillingGuardRequest>(), It.IsAny<CancellationToken>()))
            .Returns(async (BillingGuardRequest _, CancellationToken ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return BillingGuardAnswer.Decided(Denied());
            });
        var client = Client();
        client.Timeout = TimeSpan.FromMilliseconds(50);

        (await client.CheckAsync("group-1", BillingOperations.AiUse)).IsAllowed.Should().BeTrue();
    }

    [Fact]
    public void DefaultTimeoutIsTwoSeconds() => BillingGuardClient.DefaultTimeout.Should().Be(TimeSpan.FromSeconds(2));

    [Fact]
    public async Task CallerCancellationIsNotSwallowed()
    {
        _backend.Setup(b => b.CheckAsync(It.IsAny<BillingGuardRequest>(), It.IsAny<CancellationToken>()))
            .Returns(async (BillingGuardRequest _, CancellationToken ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return BillingGuardAnswer.Decided(Allowed());
            });
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var act = () => Client().CheckAsync("group-1", BillingOperations.AiUse, cancellationToken: cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task NoProjectProceedsWithoutAskingBilling()
    {
        (await Client().CheckAsync(" ", BillingOperations.AiUse)).IsAllowed.Should().BeTrue();
        _backend.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TenantIsCheckedAsItsProjectWithTheTenantAsScope()
    {
        Answers(BillingGuardAnswer.Decided(Denied(BillingOperations.AiUse)));
        var tenants = new Mock<ITenants>();
        tenants.Setup(t => t.GetTenantByID("Dgroup-1")).Returns(new Tenant { TenantId = "Dgroup-1", TenantGroupId = "group-1", DbConnectionString = "mongodb://x", JwtTokenParameters = new JwtTokenParameters { IssueDate = DateTime.UtcNow, PrivateCertificatePassword = "p" } });

        var outcome = await Client(tenants.Object).CheckTenantAsync("Dgroup-1", BillingOperations.AiUse, quantity: 3);

        outcome.IsDenied.Should().BeTrue();
        _sent.Should().Be(new BillingGuardRequest("group-1", BillingOperations.AiUse, 3, null, "Dgroup-1"));
    }

    [Fact]
    public async Task TenantWithoutProjectProceedsWithoutAskingBilling()
    {
        var tenants = new Mock<ITenants>();

        (await Client(tenants.Object).CheckTenantAsync("unknown", BillingOperations.AiUse)).IsAllowed.Should().BeTrue();

        _backend.VerifyNoOtherCalls();
        Warnings.Should().ContainSingle().Which.Should().Contain("belongs to no project");
    }
}
