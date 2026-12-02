using System.Security.Claims;
using System.Text.Json;
using Blocks.Genesis;
using DataGateway.DomainService.Authentication;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Repositories;
using DataGateway.Rest;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests.Rest;

/// <summary>
/// A stand-in for the store's transactions (<see cref="IGatewayTransactions"/>), honouring its contract without a store:
/// pinning runs the work; an all-or-nothing run calls the work once per attempt, retries a
/// <see cref="GatewayTransactionFailure.Conflict"/> at most 3 times, rethrows every other exception unchanged, and can
/// fail the commit with <see cref="CommitFailure"/>. It cannot undo writes: a test that needs a real rollback uses the
/// replica-set fixture.
/// </summary>
internal sealed class FakeGatewayTransactions : IGatewayTransactions
{
    public AtomicBatchSupport Support { get; set; } = AtomicBatchSupport.Available;

    /// <summary>Thrown by the topology check instead of answering (an unreachable source).</summary>
    public Exception? SupportFailure { get; set; }

    /// <summary>Thrown at commit, once every operation of an attempt succeeded; null commits.</summary>
    public GatewayTransactionException? CommitFailure { get; set; }

    public int SupportChecks { get; private set; }
    public int PinnedRuns { get; private set; }
    public int AtomicRuns { get; private set; }
    public int Attempts { get; private set; }
    public bool InPinnedScope { get; private set; }

    public Task<AtomicBatchSupport> CheckAtomicSupportAsync(CancellationToken cancellationToken)
    {
        SupportChecks++;
        InPinnedScope.Should().BeTrue("the topology is checked on the pinned data source");
        return SupportFailure is null ? Task.FromResult(Support) : Task.FromException<AtomicBatchSupport>(SupportFailure);
    }

    public async Task<T> RunPinnedAsync<T>(Func<Task<T>> work)
    {
        PinnedRuns++;
        InPinnedScope = true;
        try
        {
            return await work();
        }
        finally
        {
            InPinnedScope = false;
        }
    }

    public async Task<T> RunAtomicAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        AtomicRuns++;
        for (var attempt = 1; ; attempt++)
        {
            Attempts++;
            try
            {
                var result = await work(cancellationToken);
                if (CommitFailure is not null)
                    throw CommitFailure;
                return result;
            }
            catch (GatewayTransactionException ex) when (ex.Kind == GatewayTransactionFailure.Conflict && attempt <= 3 && ex != CommitFailure)
            {
                // Retried as a whole: the next attempt starts from scratch.
            }
        }
    }
}

/// <summary>Records what is logged at error level, with the exception.</summary>
internal sealed class ErrorRecordingLogger<T> : ILogger<T>
{
    public List<(string Message, Exception? Exception)> Errors { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (logLevel >= LogLevel.Error)
            Errors.Add((formatter(state, exception), exception));
    }
}

/// <summary>Builders shared by the batch service tests.</summary>
internal static class BatchTestSupport
{
    public const string Tenant = LockIn.GatewayLockInHarness.TenantId;
    public const string BatchPath = "/api/data/gateway:batch";

    public static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    /// <summary>The batch body serialized as the controller writes it.</summary>
    public static JsonElement Body(RestResult result) => JsonSerializer.SerializeToElement(result.Body, result.Body!.GetType());

    public static string[] Statuses(JsonElement body) =>
        body.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("status").GetString()!).ToArray();

    public static JsonElement Result(JsonElement body, int index) => body.GetProperty("results")[index];

    /// <summary>
    /// The request as it reaches the service: the tenant's x-blocks-key (unless left out), and for a signed-in caller a
    /// bearer token the mocked authenticator accepts. Not async, so the ambient context it sets stays with the test.
    /// </summary>
    public static DefaultHttpContext Request(string? user = "u1", string[]? roles = null, bool blocksKey = true)
    {
        var authenticated = user is not null;
        RequestContextAccessor.Current = new RequestContext { BlocksKey = blocksKey ? Tenant : string.Empty, IsRequestFromBlocksCloud = false };
        SetContext(
            userId: user ?? string.Empty,
            userName: authenticated ? $"{user}@lockin.test" : string.Empty,
            tenantId: Tenant,
            isAuthenticated: authenticated,
            roles: roles ?? []);

        ClaimsPrincipal? principal = authenticated
            ? new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(BlocksContext.TENANT_ID_CLAIM, Tenant), new Claim(BlocksContext.USER_ID_CLAIM, user!)], "Bearer"))
            : null;
        var authenticator = new Mock<DataGatewayTokenAuthenticator>(
            new Mock<ITenants>().Object, new Mock<ICacheClient>().Object, new Mock<IHttpClientFactory>().Object, new Mock<IDbRepository>().Object);
        authenticator.Setup(a => a.GetPrincipalFromTokenAsync(It.IsAny<HttpRequest>(), It.IsAny<string>())).ReturnsAsync(principal);
        var services = new ServiceCollection();
        services.AddSingleton(authenticator.Object);

        var http = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        http.Request.Method = "POST";
        http.Request.Path = BatchPath;
        if (blocksKey)
            http.Request.Headers["x-blocks-key"] = Tenant;
        if (authenticated)
            http.Request.Headers.Authorization = "Bearer test-token";
        return http;
    }
}
