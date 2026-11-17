using Blocks.Genesis;

namespace Api.Composition;

public interface IReleaseDriverRegistration
{
    Task RegisterAsync(IServiceCollection services, VaultType vaultType);
}

public static class SharedRegistrations
{
    public static IReleaseDriverRegistration ReleaseDriver { get; set; } = null!;
}
