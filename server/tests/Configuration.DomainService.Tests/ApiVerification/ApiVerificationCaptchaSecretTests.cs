using Blocks.Secrets;
using Configuration.DomainService.ApiVerification;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace Configuration.DomainService.Tests.ApiVerification;

/// <summary>Spec §6.7 and C12: the captcha secret for the shared check; never logged.</summary>
public sealed class ApiVerificationCaptchaSecretTests : IDisposable
{
    private const string Value = "very-secret-captcha-value";
    private readonly List<string> _calls = [];
    private readonly FakeSecrets _secrets;
    private readonly RecordingLogger<ApiVerificationCaptchaSecret> _logger = new();

    public ApiVerificationCaptchaSecretTests()
    {
        _secrets = new FakeSecrets(_calls);
        TestBlocksContext.Set("tenant-a", "caller", "org-1");
    }

    public void Dispose() => TestBlocksContext.Clear();

    private ApiVerificationCaptchaSecret Sut()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ISecretService>(_secrets);
        return new ApiVerificationCaptchaSecret(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), _logger);
    }

    [Fact]
    public async Task An_active_secret_is_read_in_the_environment_of_the_call()
    {
        var id = _secrets.Add(Value);

        (await Sut().GetAsync(id, CancellationToken.None)).Should().Be(Value);
        _secrets.GetValueTenants.Should().Equal("tenant-a");
    }

    [Theory]
    [InlineData(SecretStatuses.Locked)]
    [InlineData("deleted")]
    public async Task A_secret_that_is_not_active_gives_null(string status)
    {
        var id = _secrets.Add(Value, status);

        (await Sut().GetAsync(id, CancellationToken.None)).Should().BeNull();
        _calls.Should().NotContain("secret.GetValue");
    }

    [Fact]
    public async Task A_missing_secret_or_id_gives_null()
    {
        (await Sut().GetAsync("missing", CancellationToken.None)).Should().BeNull();
        (await Sut().GetAsync(" ", CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task A_vault_failure_gives_null_and_logs_neither_the_value_nor_the_id()
    {
        var id = _secrets.Add(Value);
        _secrets.GetValueThrows = new SecretVaultException($"vault down for {id}", "read", id);

        (await Sut().GetAsync(id, CancellationToken.None)).Should().BeNull();

        _logger.Entries.Should().ContainSingle();
        _logger.Entries.Should().NotContain(e => e.Message.Contains(Value) || e.Message.Contains(id) || e.Exception != null);
    }

    [Fact]
    public async Task Without_an_environment_in_the_context_nothing_is_read()
    {
        TestBlocksContext.Clear();
        var id = _secrets.Add(Value);

        (await Sut().GetAsync(id, CancellationToken.None)).Should().BeNull();
        _calls.Should().BeEmpty();
    }
}
