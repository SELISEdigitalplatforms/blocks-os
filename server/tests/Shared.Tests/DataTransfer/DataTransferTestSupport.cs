using Blocks.DataTransfer;
using Blocks.Genesis;
using Blocks.Secrets;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace Shared.Tests.DataTransfer;

internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

internal static class DataTransferTestSupport
{
    public static readonly DateTimeOffset Now = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);

    public static DataTransferHelper Helper(
        DataTransferOptions? options = null,
        ISecretService? secrets = null,
        ITenants? tenants = null) =>
        new(
            Options.Create(options ?? new DataTransferOptions()),
            secrets ?? Mock.Of<ISecretService>(),
            tenants ?? Mock.Of<ITenants>(),
            new FixedTimeProvider(Now),
            NullLogger<DataTransferHelper>.Instance);

    public static Tenant Tenant(string id, string? name, string environment) => new()
    {
        TenantId = id,
        Name = name,
        Environment = environment,
        DbConnectionString = "unused",
        JwtTokenParameters = new JwtTokenParameters { PrivateCertificatePassword = "unused", IssueDate = DateTime.UtcNow },
    };
}
