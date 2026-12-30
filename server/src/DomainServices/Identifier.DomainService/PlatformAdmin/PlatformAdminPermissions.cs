namespace Identifier.DomainService.PlatformAdmin
{
    /// <summary>
    /// The platform admin's endpoint permissions. Seeded only in the root tenant's <c>Permissions</c> collection
    /// (<c>IsBuiltIn: false</c>, so IAM never propagates them to other tenants), with the platform admin role in their
    /// <c>Roles</c>. Which role that is lives in the data, never in code.
    /// </summary>
    public static class PlatformAdminPermissions
    {
        /// <summary>Lists every tenant of the platform (paginated, safe fields only).</summary>
        public const string ReadTenants = "blocks-os::platform-admin::read-tenants";
        public const string RenewTenantCertificates = "blocks-os::platform-admin::renew-tenant-certificates";

        /// <summary>Lists, creates, edits, deletes and reorders the platform banners every app shows its users.</summary>
        public const string ManageBanners = "blocks-os::platform-admin::manage-banners";
    }
}
