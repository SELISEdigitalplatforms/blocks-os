using Blocks.Billing;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Shared.Tests.Billing;

/// <summary>[BillingGuard]: a denial answers 403 and the action is not run; anything else runs it.</summary>
public sealed class BillingGuardFilterTests : IDisposable
{
    private readonly Mock<IBillingGuardClient> _client = new(MockBehavior.Strict);

    public void Dispose() => TestBlocksContext.Clear();

    private sealed class Request
    {
        public string? TenantGroupId { get; set; }
        public List<string> Contexts { get; set; } = [];
    }

    /// <summary>Runs the filter <paramref name="guard"/> makes; returns its result and whether the action ran.</summary>
    private async Task<(IActionResult? Result, bool Ran)> RunAsync(
        BillingGuardAttribute guard, IDictionary<string, object?> arguments, bool registerClient = true, IBillingUsageCounter? counter = null)
    {
        var services = new ServiceCollection();
        if (registerClient) services.AddSingleton(_client.Object);
        if (counter is not null) services.AddSingleton(counter);
        var provider = services.BuildServiceProvider();
        var filter = (IAsyncActionFilter)guard.CreateInstance(provider);
        var http = new DefaultHttpContext { RequestServices = provider };
        var action = new ActionContext(http, new RouteData(), new ActionDescriptor());
        var executing = new ActionExecutingContext(action, [], arguments, controller: new object());
        var ran = false;
        await filter.OnActionExecutionAsync(executing, () =>
        {
            ran = true;
            return Task.FromResult(new ActionExecutedContext(action, [], new object()));
        });
        return (executing.Result, ran);
    }

    private void TenantAnswers(string tenantId, GuardOutcome outcome, decimal quantity = 1) =>
        _client.Setup(c => c.CheckTenantAsync(tenantId, BillingOperations.AiUse, quantity, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(outcome);

    [Fact]
    public async Task DeniedAnswers403AndTheActionDoesNotRun()
    {
        TestBlocksContext.Set(tenantId: "Dgroup-1");
        TenantAnswers("Dgroup-1", GuardOutcome.Deny(BillingGuardClientTests.Denied(BillingOperations.AiUse)));

        var (result, ran) = await RunAsync(new BillingGuardAttribute(BillingOperations.AiUse), new Dictionary<string, object?>());

        ran.Should().BeFalse();
        var refusal = result.Should().BeOfType<ObjectResult>().Subject;
        refusal.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        refusal.Value.Should().BeOfType<BillingRefusalResponse>().Which.Billing.Operation.Should().Be(BillingOperations.AiUse);
    }

    [Fact]
    public async Task AllowedRunsTheAction()
    {
        TestBlocksContext.Set(tenantId: "Dgroup-1");
        TenantAnswers("Dgroup-1", GuardOutcome.Allow(BillingGuardClientTests.Allowed(BillingOperations.AiUse)));

        var (result, ran) = await RunAsync(new BillingGuardAttribute(BillingOperations.AiUse), new Dictionary<string, object?>());

        ran.Should().BeTrue();
        result.Should().BeNull();
    }

    [Fact]
    public async Task FailOpenRunsTheAction()
    {
        TestBlocksContext.Set(tenantId: "Dgroup-1");
        TenantAnswers("Dgroup-1", GuardOutcome.Proceed);

        (await RunAsync(new BillingGuardAttribute(BillingOperations.AiUse), new Dictionary<string, object?>())).Ran.Should().BeTrue();
    }

    [Fact]
    public async Task NoGuardRegisteredRunsTheAction()
    {
        (await RunAsync(new BillingGuardAttribute(BillingOperations.AiUse), new Dictionary<string, object?>(), registerClient: false))
            .Ran.Should().BeTrue();
    }

    [Fact]
    public async Task ProjectFromTheRequestWithTheListSizeAsQuantity()
    {
        _client.Setup(c => c.CheckAsync("group-1", BillingOperations.EnvironmentCreate, 2, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(GuardOutcome.Deny(BillingGuardClientTests.Denied()));
        var guard = new BillingGuardAttribute(BillingOperations.EnvironmentCreate) { TenantGroupFrom = "TenantGroupId", QuantityFrom = "contexts" };

        var (result, ran) = await RunAsync(guard, new Dictionary<string, object?>
        {
            ["request"] = new Request { TenantGroupId = "group-1", Contexts = ["dev", "stg"] },
        });

        ran.Should().BeFalse();
        result.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
    }

    [Fact]
    public async Task ABlankProjectIsCheckedAsANewOne()
    {
        _client.Setup(c => c.CheckNewProjectAsync(BillingOperations.EnvironmentCreate, 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(GuardOutcome.Deny(BillingGuardClientTests.Denied()));
        var guard = new BillingGuardAttribute(BillingOperations.EnvironmentCreate) { TenantGroupFrom = "TenantGroupId", QuantityFrom = "contexts" };

        var (_, ran) = await RunAsync(guard, new Dictionary<string, object?> { ["request"] = new Request { Contexts = ["dev", "stg"] } });

        ran.Should().BeFalse();
    }

    private sealed class Counter(string operation, Func<BillingUsageCount> count) : IBillingUsageCounter
    {
        public string Operation => operation;
        public Task<BillingUsageCount> CountAsync(ActionExecutingContext context, CancellationToken cancellationToken) => Task.FromResult(count());
    }

    [Fact]
    public async Task TheOperationsCounterSendsItsCountAsCurrent()
    {
        TestBlocksContext.Set(tenantId: "Dgroup-1");
        _client.Setup(c => c.CheckTenantAsync("Dgroup-1", BillingOperations.DomainConfigure, 1, 2m, It.IsAny<CancellationToken>()))
            .ReturnsAsync(GuardOutcome.Deny(BillingGuardClientTests.Denied(BillingOperations.DomainConfigure)));

        var (result, ran) = await RunAsync(new BillingGuardAttribute(BillingOperations.DomainConfigure), new Dictionary<string, object?>(),
            counter: new Counter(BillingOperations.DomainConfigure, () => new BillingUsageCount(2)));

        ran.Should().BeFalse();
        result.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
    }

    [Fact]
    public async Task ACounterThatKnowsHowMuchIsAddedSetsTheQuantity()
    {
        _client.Setup(c => c.CheckAsync("group-1", BillingOperations.MemberAdd, 4, 2m, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(GuardOutcome.Deny(BillingGuardClientTests.Denied(BillingOperations.MemberAdd)));

        var (_, ran) = await RunAsync(
            new BillingGuardAttribute(BillingOperations.MemberAdd) { TenantGroupFrom = "TenantGroupId" },
            new Dictionary<string, object?> { ["request"] = new Request { TenantGroupId = "group-1" } },
            counter: new Counter(BillingOperations.MemberAdd, () => new BillingUsageCount(2, Adds: 4)));

        ran.Should().BeFalse();
    }

    [Fact]
    public async Task AnActionThatAddsNothingRunsWithoutAsking()
    {
        TestBlocksContext.Set(tenantId: "Dgroup-1");

        var (result, ran) = await RunAsync(new BillingGuardAttribute(BillingOperations.DomainConfigure), new Dictionary<string, object?>(),
            counter: new Counter(BillingOperations.DomainConfigure, () => BillingUsageCount.Nothing));

        ran.Should().BeTrue();
        result.Should().BeNull();
        _client.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AFailingCounterOrAnotherOperationsCounterChecksWithoutACount()
    {
        TestBlocksContext.Set(tenantId: "Dgroup-1");
        _client.Setup(c => c.CheckTenantAsync("Dgroup-1", BillingOperations.DomainConfigure, 1, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(GuardOutcome.Allow(BillingGuardClientTests.Allowed(BillingOperations.DomainConfigure)));

        var failing = await RunAsync(new BillingGuardAttribute(BillingOperations.DomainConfigure), new Dictionary<string, object?>(),
            counter: new Counter(BillingOperations.DomainConfigure, () => throw new InvalidOperationException("down")));
        var other = await RunAsync(new BillingGuardAttribute(BillingOperations.DomainConfigure), new Dictionary<string, object?>(),
            counter: new Counter(BillingOperations.AiUse, () => new BillingUsageCount(9)));

        failing.Ran.Should().BeTrue();
        other.Ran.Should().BeTrue();
    }
}
