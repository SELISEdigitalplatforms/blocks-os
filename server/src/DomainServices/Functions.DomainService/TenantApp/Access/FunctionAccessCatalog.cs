namespace Functions.DomainService.TenantApp.Access
{
    /// <summary>Fixed names of the project's IAM collections the "Who can call" panel reads.</summary>
    public static class FunctionAccessCatalog
    {
        public const string PermissionsCollection = "Permissions";
        public const string RolesCollection = "Roles";
        public const string UsersCollection = "Users";
        public const string OrganizationsCollection = "Organizations";

        /// <summary>The IAM organization every project has (IAM <c>IdpConstants.DefaultOrganizationId</c>).</summary>
        public const string DefaultOrganization = "default";

        /// <summary>
        /// An organization id that may name a field path (<c>Permissions.&lt;id&gt;</c> of a user): no dot, no <c>$</c>, not
        /// blank, at most 128 characters.
        /// </summary>
        public static bool IsSafeOrganizationId(string? organizationId)
            => !string.IsNullOrWhiteSpace(organizationId) && organizationId.Length <= 128 && !organizationId.Contains('.') && !organizationId.Contains('$');
    }
}
