using Blocks.Genesis;
using Blocks.Genesis.Entities.Iam;
using MongoDB.Driver;

namespace Configuration.DomainService.ApiVerification;

/// <summary>
/// Whether MFA is enabled in the environment, read as blocks-iam reads it (spec §6.6): the key <c>mfa-config</c> in
/// <c>KeyValueStores</c>, else the document <c>Default</c> in <c>MfaConfigurations</c>; neither means off. Read only.
/// </summary>
public interface IMfaAvailability
{
    Task<bool> IsEnabledAsync(CancellationToken cancellationToken);
}

public sealed class MfaAvailability(IKeyValueStore store, IDbContextProvider dbContextProvider) : IMfaAvailability
{
    public const string StoreKey = "mfa-config";
    public const string OlderCollectionName = "MfaConfigurations";
    public const string OlderDocumentName = "Default";

    public async Task<bool> IsEnabledAsync(CancellationToken cancellationToken)
    {
        var configuration = await store.GetAsync<MfaConfiguration>(StoreKey, impersonated: true, cancellationToken).ConfigureAwait(false);
        if (configuration is null)
        {
            var collection = dbContextProvider.GetCollection<MfaConfiguration>(OlderCollectionName)
                ?? throw new InvalidOperationException("No environment database in the current context.");
            configuration = await collection
                .Find(Builders<MfaConfiguration>.Filter.Eq(c => c.Name, OlderDocumentName))
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        return IsEnabled(configuration);
    }

    /// <summary>On, and email or authenticator app codes are allowed.</summary>
    public static bool IsEnabled(MfaConfiguration? configuration) =>
        configuration is { EnableMfa: true }
        && configuration.UserMfaTypes?.Exists(t => t is UserMfaType.Email or UserMfaType.TOTP) == true;
}
