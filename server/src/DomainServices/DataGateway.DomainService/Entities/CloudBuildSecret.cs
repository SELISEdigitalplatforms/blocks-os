using Blocks.Genesis;
using DataGateway.DomainService.Services;
using Microsoft.Extensions.Logging;
using System.Reflection;

namespace DataGateway.DomainService.Entities
{
    public sealed class CloudBuildSecret : ICloudBuildSecret
    {
        public string? ChatGptEncryptedSecret { get; set; }
        public string? ChatGptEncryptionKey { get; set; }

        /// <summary>
        /// Reads the secret from the cloud vault. Missing or empty values are reported to <paramref name="logger"/> by
        /// name only, never by value.
        /// </summary>
        public static async Task<ICloudBuildSecret> ProcessBlocksSecret(VaultType vaultType = VaultType.Azure, ILogger? logger = null)
        {
             IVault cloudVault = Vault.GetCloudVault(vaultType);
            var blocksSecret = new CloudBuildSecret();
            PropertyInfo[] properties = typeof(CloudBuildSecret).GetProperties();
            var blocksSecretVault = await cloudVault.ProcessSecretsAsync(properties.Select(x => x.Name).ToList());

            foreach (PropertyInfo property in properties)
            {
                string propertyName = property.Name;
                var isExist = blocksSecretVault.TryGetValue(propertyName, out var retrievedValue);

                if (isExist && !string.IsNullOrWhiteSpace(retrievedValue))
                {
                    object convertedValue = ConvertValue(retrievedValue, property.PropertyType, logger);
                    UpdateProperty(blocksSecret, propertyName, convertedValue, logger);
                }
                else if (!isExist)
                {
                    logger?.LogWarning("Secret property {PropertyName} not found in the vault", propertyName);
                }
                else if (string.IsNullOrWhiteSpace(retrievedValue))
                {
                    logger?.LogWarning("Secret property {PropertyName} is empty in the vault", propertyName);
                }
            }

            return blocksSecret;
        }



        public static void UpdateProperty<T>(T blocksSecret, string propertyName, object propertyValue, ILogger? logger = null) where T : class
        {
            var property = blocksSecret.GetType().GetProperty(propertyName);

            if (property != null && property.CanWrite)
            {
                property.SetValue(blocksSecret, propertyValue);
            }
            else
            {
                logger?.LogWarning("Secret property {PropertyName} not found or read-only", propertyName);
            }
        }

        public static object ConvertValue(string value, Type targetType, ILogger? logger = null)
        {
            if (targetType != typeof(string))
            {
                try
                {
                    return Convert.ChangeType(value, targetType);
                }
                catch (Exception e)
                {
                    // The type only: the message of a failed conversion can quote the secret value.
                    logger?.LogWarning("A secret value could not be converted to {TargetType} ({ErrorType}); the raw string is kept",
                        targetType.Name, e.GetType().Name);
                }
            }
            return value;
        }
    }
}
