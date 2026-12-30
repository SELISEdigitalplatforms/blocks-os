using Blocks.Genesis;
using Blocks.Genesis.Entities.Data;
using Blocks.TestSupport;
using DataGateway.DomainService.Gateway;
using DataGateway.DomainService.Models.Constants;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static DataGateway.DomainService.Tests.TestSupport;

namespace DataGateway.DomainService.Tests.Gateway;

/// <summary>
/// The Data Gateway action check of SPEC36 §6.7: an environment member needs <c>data-gateway::read-records</c> to read
/// and <c>data-gateway::change-records</c> to write, decided after the tenant check and before the public shortcut,
/// from the member access Genesis put on the request. A request without one is decided as before.
/// </summary>
[Collection("ContextSerial")]
public class SchemaAccessGateMemberAccessTests : IDisposable
{
    private readonly CapturingLoggerProvider _logs = new();

    public SchemaAccessGateMemberAccessTests() => SetContext(tenantId: "tenant-1", impersonated: true);

    public void Dispose()
    {
        ClearContext();
        _logs.Dispose();
        GC.SuppressFinalize(this);
    }

    private DefaultHttpContext Request(MemberAccess? access, MemberAccessMode? mode = MemberAccessMode.Enforce, bool authenticated = true)
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddProvider(_logs));
        if (mode is not null)
        {
            services.AddSingleton(new MemberAccessSettings(mode.Value, "test"));
        }

        var httpContext = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        httpContext.Request.Headers[GraphQlConstant.BlocksKeyHeaderKey] = "tenant-1";
        if (authenticated)
        {
            httpContext.Request.Headers.Authorization = "Bearer token";
            httpContext.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(authenticationType: "Test"));
        }

        if (access is not null)
        {
            httpContext.WithMemberAccess(access);
        }

        return httpContext;
    }

    [Theory]
    [InlineData(SchemaAccessIntent.Read)]
    [InlineData(SchemaAccessIntent.Write)]
    public void WithoutAMemberAccess_TheDecisionIsUnchanged(SchemaAccessIntent intent)
    {
        // C11 / example 12: a project's own token or an anonymous caller carries no member access.
        SchemaAccessGate.Check(Request(access: null, authenticated: false), SchemaAccessLevel.Public, intent)
            .Should().Be(SchemaAccessDecision.Allowed);
        SchemaAccessGate.Check(Request(access: null, authenticated: false), SchemaAccessLevel.User, intent)
            .Should().Be(SchemaAccessDecision.NotAuthenticated);
    }

    [Fact]
    public void AMemberWithReadRecords_Reads_AsToday()
    {
        // H10
        var request = Request(MemberAccessTestSupport.Member(SchemaAccessGate.ReadRecordsOperation));

        SchemaAccessGate.Check(request, SchemaAccessLevel.User, SchemaAccessIntent.Read).Should().Be(SchemaAccessDecision.Allowed);
        SchemaAccessGate.Check(request, SchemaAccessLevel.Public, SchemaAccessIntent.Read).Should().Be(SchemaAccessDecision.Allowed);
    }

    [Fact]
    public void AMemberWithChangeRecords_Writes_AsToday()
    {
        // H11
        var request = Request(MemberAccessTestSupport.Member(SchemaAccessGate.ChangeRecordsOperation));

        SchemaAccessGate.Check(request, SchemaAccessLevel.User, SchemaAccessIntent.Write).Should().Be(SchemaAccessDecision.Allowed);
    }

    [Fact]
    public void AMemberWithoutChangeRecords_IsRefusedAWrite_EvenOnAPublicSchema_InEnforce()
    {
        // C9 / example 7: decided before the public shortcut.
        var request = Request(MemberAccessTestSupport.Member(SchemaAccessGate.ReadRecordsOperation));

        SchemaAccessGate.Check(request, SchemaAccessLevel.Public, SchemaAccessIntent.Write).Should().Be(SchemaAccessDecision.FeatureDenied);
    }

    [Fact]
    public void AMemberWithOnlyChangeRecords_IsRefusedARead_InEnforce()
    {
        // C10 / D7
        var request = Request(MemberAccessTestSupport.Member(SchemaAccessGate.ChangeRecordsOperation));

        SchemaAccessGate.Check(request, SchemaAccessLevel.User, SchemaAccessIntent.Read).Should().Be(SchemaAccessDecision.FeatureDenied);
    }

    [Fact]
    public void FullAccess_PassesBothWays()
    {
        foreach (var access in new[] { MemberAccessTestSupport.Owner(), MemberAccessTestSupport.Member("*") })
        {
            var request = Request(access);
            SchemaAccessGate.Check(request, SchemaAccessLevel.Public, SchemaAccessIntent.Read).Should().Be(SchemaAccessDecision.Allowed);
            SchemaAccessGate.Check(request, SchemaAccessLevel.Public, SchemaAccessIntent.Write).Should().Be(SchemaAccessDecision.Allowed);
        }
    }

    [Fact]
    public void AnUnlistedGrant_OpensNothing()
    {
        // C8: a value no document lists is never one of the two actions.
        var request = Request(MemberAccessTestSupport.Member("data-gateway::fly", "secrets::view"));

        SchemaAccessGate.Check(request, SchemaAccessLevel.Public, SchemaAccessIntent.Read).Should().Be(SchemaAccessDecision.FeatureDenied);
    }

    [Fact]
    public void TheTenantCheck_StillComesFirst()
    {
        var request = Request(MemberAccessTestSupport.Member());
        request.Request.Headers[GraphQlConstant.BlocksKeyHeaderKey] = "other-tenant";
        SetBlocksCloud(false);

        SchemaAccessGate.Check(request, SchemaAccessLevel.Public, SchemaAccessIntent.Read).Should().Be(SchemaAccessDecision.InvalidTenant);
    }

    [Fact]
    public void Audit_LetsTheCallThrough_AndLogsOneWarningPerAction()
    {
        // H14: Audit never refuses; the log names what Enforce would refuse, once per request and action.
        var request = Request(MemberAccessTestSupport.Member(), MemberAccessMode.Audit);

        SchemaAccessGate.Check(request, SchemaAccessLevel.Public, SchemaAccessIntent.Write).Should().Be(SchemaAccessDecision.Allowed);
        SchemaAccessGate.Check(request, SchemaAccessLevel.Public, SchemaAccessIntent.Write).Should().Be(SchemaAccessDecision.Allowed);
        SchemaAccessGate.Check(request, SchemaAccessLevel.Public, SchemaAccessIntent.Read).Should().Be(SchemaAccessDecision.Allowed);

        var warnings = _logs.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message).ToList();
        warnings.Should().HaveCount(2);
        warnings.Should().ContainSingle(message => message.Contains("Audited") && message.Contains(SchemaAccessGate.ChangeRecordsOperation));
        warnings.Should().ContainSingle(message => message.Contains("Audited") && message.Contains(SchemaAccessGate.ReadRecordsOperation));
    }

    [Fact]
    public void Enforce_LogsTheRefusal()
    {
        var request = Request(MemberAccessTestSupport.Member(), MemberAccessMode.Enforce);

        SchemaAccessGate.Check(request, SchemaAccessLevel.Public, SchemaAccessIntent.Read).Should().Be(SchemaAccessDecision.FeatureDenied);

        _logs.Entries.Should().ContainSingle(entry => entry.Level == LogLevel.Warning && entry.Message.Contains("Refused"));
    }

    [Fact]
    public void AMemberAccessWithoutRegisteredSettings_IsEnforced()
    {
        // The access is only put on a request while the check runs, so the gate fails closed without settings.
        var request = Request(MemberAccessTestSupport.Member(), mode: null);

        SchemaAccessGate.Check(request, SchemaAccessLevel.Public, SchemaAccessIntent.Read).Should().Be(SchemaAccessDecision.FeatureDenied);
    }

    [Fact]
    public void AMemberAccessOnARequestWithoutServices_IsEnforced()
    {
        var request = new DefaultHttpContext();
        request.Request.Headers[GraphQlConstant.BlocksKeyHeaderKey] = "tenant-1";
        request.WithMemberAccess(MemberAccessTestSupport.Member());

        SchemaAccessGate.Check(request, SchemaAccessLevel.Public, SchemaAccessIntent.Read).Should().Be(SchemaAccessDecision.FeatureDenied);
    }

    internal sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public ILogger CreateLogger(string categoryName) => new Logger(this);

        public void Dispose()
        {
            // Nothing to release.
        }

        private sealed class Logger(CapturingLoggerProvider owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (owner.Entries)
                {
                    owner.Entries.Add((logLevel, formatter(state, exception)));
                }
            }
        }
    }
}
