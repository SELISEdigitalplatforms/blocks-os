using System.Net;
using Api.Composition.Os;
using FluentAssertions;
using Identifier.DomainService.Projects;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using BaseApiResponse = ReleaseDriver.BaseApiResponse;
using CustomDomainUsage = ReleaseDriver.CustomDomainUsage;
using IReleaseDriverService = ReleaseDriver.IReleaseDriverService;

namespace Api.Tests.Os.Services;

/// <summary>
/// <see cref="RepositoryDomainUsageAdapter"/> maps the Release driver's usage lookup to the domain guard's answer
/// (spec #330 C12): only a successful answer carrying a <see cref="CustomDomainUsage"/> counts as checked.
/// </summary>
public sealed class RepositoryDomainUsageAdapterTests
{
    private const string Domain = "https://asif.example.online";

    private readonly Mock<IReleaseDriverService> _driver = new();
    private readonly RecordingLogger _logger = new();

    private RepositoryDomainUsageAdapter Adapter()
    {
        var services = new ServiceCollection();
        // Scoped, as the Api registers the driver: the adapter must resolve it inside a scope of its own (C19).
        services.AddScoped(_ => _driver.Object);
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        return new RepositoryDomainUsageAdapter(provider.GetRequiredService<IServiceScopeFactory>(), _logger);
    }

    private void DriverAnswers(BaseApiResponse response) =>
        _driver.Setup(d => d.GetCustomDomainUsageAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(response);

    [Fact]
    public async Task A_domain_in_use_is_checked_and_in_use_with_the_repository_name()
    {
        DriverAnswers(new BaseApiResponse
        {
            IsSuccess = true,
            StatusCode = HttpStatusCode.OK,
            Data = new CustomDomainUsage { InUse = true, RepoId = "r1", RepoName = "org/app" }
        });

        var usage = await Adapter().GetUsageAsync("t1", Domain);

        usage.Should().Be(new RepositoryDomainUsageResult(Checked: true, InUse: true, RepoName: "org/app"));
        // C11: the edited project and the stored host, passed through unchanged.
        _driver.Verify(d => d.GetCustomDomainUsageAsync("t1", Domain), Times.Once);
    }

    [Fact]
    public async Task A_domain_not_in_use_is_checked_and_free()
    {
        DriverAnswers(new BaseApiResponse { IsSuccess = true, StatusCode = HttpStatusCode.OK, Data = new CustomDomainUsage { InUse = false } });

        var usage = await Adapter().GetUsageAsync("t1", Domain);

        usage.Should().Be(new RepositoryDomainUsageResult(Checked: true, InUse: false, RepoName: null));
    }

    [Fact]
    public async Task A_refused_lookup_is_not_checked()
    {
        DriverAnswers(new BaseApiResponse { IsSuccess = false, StatusCode = HttpStatusCode.InternalServerError, Message = "Couldn't check whether a repository uses this domain." });

        var usage = await Adapter().GetUsageAsync("t1", Domain);

        usage.Checked.Should().BeFalse();
        usage.InUse.Should().BeFalse();
        _logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains("t1") && e.Message.Contains(Domain));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("in use")]
    public async Task A_successful_answer_without_a_usage_is_not_checked(object? data)
    {
        DriverAnswers(new BaseApiResponse { IsSuccess = true, StatusCode = HttpStatusCode.OK, Data = data });

        var usage = await Adapter().GetUsageAsync("t1", Domain);

        usage.Checked.Should().BeFalse();
    }

    [Fact]
    public async Task No_answer_at_all_is_not_checked()
    {
        _driver.Setup(d => d.GetCustomDomainUsageAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync((BaseApiResponse)null!);

        var usage = await Adapter().GetUsageAsync("t1", Domain);

        usage.Checked.Should().BeFalse();
    }

    [Fact]
    public async Task A_throwing_driver_is_not_checked_and_is_logged_with_the_tenant_and_domain()
    {
        var failure = new TimeoutException("lookup timed out");
        _driver.Setup(d => d.GetCustomDomainUsageAsync(It.IsAny<string>(), It.IsAny<string>())).ThrowsAsync(failure);

        var usage = await Adapter().GetUsageAsync("t1", Domain);

        usage.Should().Be(new RepositoryDomainUsageResult(Checked: false, InUse: false, RepoName: null));
        _logger.Entries.Should().ContainSingle(e =>
            e.Level == LogLevel.Error && e.Exception == failure && e.Message.Contains("t1") && e.Message.Contains(Domain));
    }

    [Theory]
    [InlineData("http://localhost:3000")]
    [InlineData("https://my_app.example.com")]
    public async Task A_host_the_driver_cannot_hold_is_free_without_a_lookup(string domain)
    {
        // The driver refuses these hosts (400), which would otherwise fail the guard closed forever.
        DriverAnswers(new BaseApiResponse { IsSuccess = false, StatusCode = HttpStatusCode.BadRequest });

        var usage = await Adapter().GetUsageAsync("t1", domain);

        usage.Should().Be(new RepositoryDomainUsageResult(Checked: true, InUse: false, RepoName: null));
        _driver.Verify(d => d.GetCustomDomainUsageAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task A_driver_that_cannot_be_resolved_is_not_checked()
    {
        var provider = new ServiceCollection().BuildServiceProvider();
        var adapter = new RepositoryDomainUsageAdapter(provider.GetRequiredService<IServiceScopeFactory>(), _logger);

        var usage = await adapter.GetUsageAsync("t1", Domain);

        usage.Checked.Should().BeFalse();
    }

    private sealed class RecordingLogger : ILogger<RepositoryDomainUsageAdapter>
    {
        public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception), exception));
    }
}
