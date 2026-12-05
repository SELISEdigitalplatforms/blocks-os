using System.Diagnostics.CodeAnalysis;
using Blocks.Genesis;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;

namespace Identifier.DomainService.Shared
{
    /// <summary>
    /// The form of <see cref="Tenant.DbConnectionString"/> that may leave this process: the tenant record in Mongo and
    /// the <c>tenant::updates</c> broadcast. A tenant from the Genesis cache (<c>ITenants.GetTenantByID</c>) holds the
    /// plain string; when an encryption key is configured, the plain string is replaced by its encrypted form. An
    /// already encrypted value, or any value while no key is configured, is kept as is.
    /// </summary>
    public static class TenantStoredForm
    {
        /// <summary>
        /// A tenant safe to store or broadcast. The same object when nothing must change; otherwise a copy with the
        /// encrypted connection string, so the caller's object (maybe the cached instance, which must stay plain) is not changed.
        /// </summary>
        [return: NotNullIfNotNull(nameof(tenant))]
        public static Tenant? ToStoredCopy(this ITenantDbConnectionProtector protector, Tenant? tenant)
        {
            ArgumentNullException.ThrowIfNull(protector);
            if (tenant is null || !NeedsEncryption(protector, tenant.DbConnectionString))
            {
                return tenant;
            }

            var copy = BsonSerializer.Deserialize<Tenant>(tenant.ToBsonDocument());
            copy.DbConnectionString = protector.Encrypt(tenant.TenantId, tenant.DbConnectionString);
            return copy;
        }

        private static bool NeedsEncryption(ITenantDbConnectionProtector protector, string? connectionString) =>
            protector.CanEncrypt
            && !string.IsNullOrEmpty(connectionString)
            && !TenantDbConnectionProtector.IsEncrypted(connectionString);
    }
}
