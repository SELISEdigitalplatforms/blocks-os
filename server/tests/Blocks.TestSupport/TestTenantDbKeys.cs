using Blocks.Genesis;

namespace Blocks.TestSupport;

/// <summary>
/// Fake key rings for tenant DB connection string encryption (Genesis <see cref="TenantDbConnectionProtector"/>).
/// Test-only bytes; never a real key.
/// </summary>
public static class TestTenantDbKeys
{
    /// <summary>One key, version "t1" (32 bytes of 0x11).</summary>
    public const string KeyRing = "t1:ERERERERERERERERERERERERERERERERERERERERERE=";

    /// <summary>A different key under the same version, so values from <see cref="KeyRing"/> fail to decrypt.</summary>
    public const string OtherKeyRing = "t1:IiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiI=";

    /// <summary>Protector with the test key: encrypts and decrypts.</summary>
    public static ITenantDbConnectionProtector Protector() => new TenantDbConnectionProtector(KeyRing);

    /// <summary>Protector with no key: plain values only, as before the rollout.</summary>
    public static ITenantDbConnectionProtector NoKey() => new TenantDbConnectionProtector(null);

    /// <summary>The stored (encrypted) form of a plain connection string for a tenant.</summary>
    public static string Encrypt(string tenantId, string plainConnectionString) =>
        Protector().Encrypt(tenantId, plainConnectionString);
}
