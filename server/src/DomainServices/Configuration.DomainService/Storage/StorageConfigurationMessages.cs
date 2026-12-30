namespace Configuration.DomainService.Storage
{
    /// <summary>Error texts of the storage configuration API (shared by the validator and the service).</summary>
    public static class StorageConfigurationMessages
    {
        public const string NameNotUnique = "Name should be unique";
        public const string HostNotPublic = "Host must be a server with a public address.";
        public const string HostKeyFingerprintInvalid = "HostKeyFingerprint must be one or more SHA-256 fingerprints (SHA256:...), separated by commas.";
        public const string NotFound = "Storage configuration not found.";
    }
}
