namespace DataGateway.DomainService.Helpers;

/// <summary>
/// Collections the platform keeps in a project's database for its own use (configuration, metadata, audit,
/// jobs). A tenant Entity schema must never point at one: the gateway would read and write it as tenant data.
/// System entities (users, roles, identity providers and the like) are reserved separately, through their
/// <c>IsSystemEntity</c> schema documents; this list covers the platform collections that have no schema
/// document. Names a customer might use for their own data (such as Files or Schedules) are not listed.
/// </summary>
public static class ReservedCollectionNames
{
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        // Configuration and secrets. "Secrets" is the older configuration collection that Genesis still falls back
        // to when a key is not in KeyValueStores (KeyValueConfigurationOptions.DefaultFallbackCollectionName).
        "KeyValueStores", "Secrets", "DataServiceConfigurations", "IdentityConfigurations", "StorageConfigurations",
        "NotificationConfigurations", "MailServerConfigurations", "MonitorConfigurations", "TenantConfigurations",
        "TenantCertificates", "TenantAssets", "Tenants", "SocialLoginCredentials", "ThirdPartyJWTClaims",
        "JwtThirdPartyProviders", "IntegrationSetups", "IntegrationRequests", "IntegrationTemplates",
        "UilmStorageSettings", "LmtArchiveRestoreConfigurations", "FunctionEventSettings", "BlocksManagedServices",
        "ResourceLimits", "ProjectPeoples", "ProjectAccessAudits", "ApiVerificationRules",

        // Sign-in codes, provider credentials and settings kept by the other platform services (IAM, Release, Agents,
        // Utilities, Localization, Logic)
        "IdpAuthorizationCodes", "RepositoryTokens", "HostingProviders", "BlocksLLMModelConfigs",
        "CustomLLMModelConfigs", "ToolUserSecrets", "IntegrationCredentials", "PaymentProviders", "DriveConnections",
        "CaptchaConfigurations", "FirebaseConfiguration", "BlocksWebhooks",

        // Data gateway metadata
        "SchemaDefinitions", "SchemaChangeLogs", "SchemaPublishStates", "PublishedSchemaSnapshotChunks",
        "DataValidations", "DataAccessPolicys",

        // Access policies and audit
        "ObjectAccessPolicies", "ObjectAuditLogs", "ContentAccessPolicies", "ContentAuditLogs",
        "DataTransferAuditLogs", "DataTransferJobs", "SecretAuditLogs",

        // Platform jobs, executions and trackers
        "ScheduleExecutions", "WorkflowItemExecutions", "WebhookDeliveries", "MigrationTrackers",
        "ProjectStatusTracers", "LogTraceRestoreRequests", "LogTraceRestoreFileProgress", "LogTraceBackupJobs",
        "TraceBackupFileProgressTracker", "ServiceLogBackupFileProgressTracker", "LogBackupFileProgressTracker",
        "LogBlobUploadProgressTracker", "ArchiveHydrationJobs", "FailedArchiveLogs", "FailedArchiveTraces",
        "NotificationDevices", "NotificationPushDedup", "OfflineNotifications", "BlocksGuids",

        // Storage metadata
        "FileDirectories", "FileVersions",
    };

    /// <summary>True when <paramref name="collectionName"/>, trimmed and in any letter case, is a platform collection.</summary>
    public static bool Contains(string? collectionName) =>
        !string.IsNullOrWhiteSpace(collectionName) && Names.Contains(collectionName.Trim());
}
