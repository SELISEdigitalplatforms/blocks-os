using System.Diagnostics;
using Blocks.Genesis;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.GraphQL;
using DataGateway.DomainService.Helpers;
using DataGateway.DomainService.Tests.Rest;
using DataGateway.Rest;
using DataGateway.Rest.Batch;
using DataGateway.Rest.Entities;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests.Gateway;

/// <summary>
/// The gateway rate limit's settings and the request-log entry of a refused request. What is counted and answered is
/// tested over HTTP (<c>Api.Tests</c>, <c>GatewayRateLimitTests</c>).
/// </summary>
[Collection("ContextSerial")]
public sealed class GatewayRateLimitTests : IDisposable
{
    private readonly Activity _activity = new Activity("rate-limit-test").SetIdFormat(ActivityIdFormat.W3C).Start();

    public void Dispose()
    {
        _activity.Dispose();
        ClearContext();
    }

    // ---- settings ----

    private static ServiceProvider Registered(Mock<ILogger>? logger, params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => KeyValuePair.Create(s.Key, (string?)s.Value))).Build();
        var services = new ServiceCollection();
        var factory = new Mock<ILoggerFactory>();
        factory.Setup(f => f.CreateLogger(It.IsAny<string>())).Returns((logger ?? new Mock<ILogger>()).Object);
        services.AddSingleton(factory.Object);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddDataGatewayRateLimit(configuration);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Options_Default_ToOn_And6000AnonymousPerMinute()
    {
        using var provider = Registered(null);

        var options = provider.GetRequiredService<IOptions<GatewayRateLimitOptions>>().Value;

        options.Enabled.Should().BeTrue();
        options.AnonymousPerMinute.Should().Be(6000);
    }

    [Fact]
    public void Options_AreBoundFromTheRateLimitsSection()
    {
        using var provider = Registered(null, ("DataGateway:RateLimits:Enabled", "false"), ("DataGateway:RateLimits:AnonymousPerMinute", "12"));

        var options = provider.GetRequiredService<IOptions<GatewayRateLimitOptions>>().Value;

        options.Enabled.Should().BeFalse();
        options.AnonymousPerMinute.Should().Be(12);
    }

    [Fact]
    public void Options_NegativeAnonymousLimit_FailsAtStartup()
    {
        using var provider = Registered(null, ("DataGateway:RateLimits:AnonymousPerMinute", "-1"));

        provider.Invoking(p => p.GetRequiredService<IStartupValidator>().Validate())
            .Should().Throw<OptionsValidationException>()
            .WithMessage("DataGateway:RateLimits:AnonymousPerMinute must not be negative.");
    }

    [Theory]
    [InlineData("false", 1)]
    [InlineData("true", 0)]
    public async Task Startup_WarnsOnce_OnlyWhenOff(string enabled, int warnings)
    {
        var logger = new Mock<ILogger>();
        logger.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        await using var provider = Registered(logger, ("DataGateway:RateLimits:Enabled", enabled));

        foreach (var service in provider.GetServices<IHostedService>())
            await service.StartAsync(CancellationToken.None);

        logger.Invocations.Where(i => i.Method.Name == nameof(ILogger.Log) && (LogLevel)i.Arguments[0] == LogLevel.Warning)
            .Should().HaveCount(warnings);
    }

    // ---- the request log ----

    /// <summary>The batch tests' request, with a counter that refuses everyone.</summary>
    private static DefaultHttpContext RefusedRequest(string? user)
    {
        var http = BatchTestSupport.Request(user);
        var limiter = new Mock<IUserRateLimiter>();
        RateLimitDecision? refused = new RateLimitDecision(false, 0, 5);
        limiter.Setup(l => l.TryAcquireAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(refused);
        limiter.Setup(l => l.TryAcquireAsync(It.IsAny<string>(), It.IsAny<RateLimitRule>(), It.IsAny<CancellationToken>())).ReturnsAsync(refused);
        var services = new ServiceCollection();
        services.AddSingleton(http.RequestServices.GetRequiredService<Authentication.DataGatewayTokenAuthenticator>());
        services.AddSingleton(limiter.Object);
        services.AddSingleton(new UserRateLimitSettings(5, "test", "os-test"));
        http.RequestServices = services.BuildServiceProvider();
        http.Response.Body = new MemoryStream();
        return http;
    }

    private Dictionary<string, object?> LogEntry() =>
        _activity.TagObjects.Single(t => t.Key == "GatewayOperation").Value.Should().BeOfType<Dictionary<string, object?>>().Subject;

    private static GatewayOperationSteps Steps(ILogger<GatewayOperationSteps> logger) =>
        new(Mock.Of<IEntityModelProvider>(MockBehavior.Strict), Resolver(), Principals(), Options.Create(new RestLimits()), logger);

    [Fact]
    public async Task RefusedRest_IsLoggedAsARefusal_NotAsAnError()
    {
        var logger = new ErrorRecordingLogger<GatewayRestService>();
        var service = new GatewayRestService(
            Mock.Of<IGatewayDataEngine>(MockBehavior.Strict), Mock.Of<IEntityModelProvider>(MockBehavior.Strict),
            Resolver(), Principals(), Options.Create(new RestLimits()), logger);

        var result = await service.GetAsync(RefusedRequest("u1"), "Person", null);

        result.StatusCode.Should().Be(429);
        LogEntry().Should().Contain("FailureKind", GatewayFailureKind.BadRequest).And.Contain("FailureCode", "RATE_LIMITED");
        logger.Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task RefusedBatch_IsLoggedAsARefusal_NotAsAnError()
    {
        var logger = new ErrorRecordingLogger<GatewayBatchService>();
        var transactions = new FakeGatewayTransactions();
        var service = new GatewayBatchService(
            Mock.Of<IGatewayDataEngine>(MockBehavior.Strict), Steps(new ErrorRecordingLogger<GatewayOperationSteps>()), transactions, logger);

        var result = await service.RunAsync(RefusedRequest(null), BatchTestSupport.Json("""{"operations":[]}"""));

        result.StatusCode.Should().Be(429);
        transactions.PinnedRuns.Should().Be(0);
        LogEntry().Should().Contain("FailureKind", GatewayFailureKind.BadRequest).And.Contain("FailureCode", "RATE_LIMITED");
        logger.Errors.Should().BeEmpty();
    }

    [Theory]
    [InlineData("u1")]
    [InlineData(null)]
    public async Task RefusedGraphQL_IsLoggedAsARefusal(string? user)
    {
        // No schema service is registered, so reaching for one would throw.
        var http = RefusedRequest(user);

        await DataGatewayGraphQLEndpointExtensions.HandleDataGatewayRequestAsync(http);

        http.Response.StatusCode.Should().Be(429);
        LogEntry().Should().Contain("FailureKind", GatewayFailureKind.BadRequest);
    }
}
