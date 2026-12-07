using System.Security.Cryptography;
using System.Text;
using Blocks.Genesis.Entities.Iam;

namespace Functions.DomainService.TenantApp.Access
{
    /// <summary>
    /// Fixed data of the function permissions OS keeps in the project's IAM <c>Permissions</c> collection (same document
    /// as blocks-iam <c>ResourceMutationService.ProcessCreatePermissionRequestAsync</c> / <c>InsertPermissionForAllOrg</c>).
    /// </summary>
    public static class FunctionAccessCatalog
    {
        public const string PermissionsCollection = "Permissions";
        public const string RolesCollection = "Roles";
        public const string UsersCollection = "Users";
        public const string OrganizationsCollection = "Organizations";

        /// <summary>The IAM organization every project has (IAM <c>IdpConstants.DefaultOrganizationId</c>).</summary>
        public const string DefaultOrganization = "default";

        /// <summary>Resource group of function permissions: the IAM role page shows them as the group "Functions".</summary>
        public const string ResourceGroup = "functions";

        /// <summary>Tag of every permission OS made for a function; only these are ever archived by OS.</summary>
        public const string Tag = "function-app";

        /// <summary>Second tag: which function made it (<c>function:&lt;id&gt;</c>), so the IAM role page can link to its settings.</summary>
        public static string FunctionTag(string functionId) => "function:" + functionId;

        private const string Separator = "::";
        private const int EndpointParts = 3;

        /// <summary>
        /// IAM accepts <see cref="ResourceType.Endpoint"/> only for <c>Service::Controller::Action</c>; any other resource is
        /// stored as <see cref="ResourceType.FrontendAction"/> so the IAM permission page can still edit it.
        /// </summary>
        public static ResourceType TypeOf(string resource)
        {
            var parts = resource.Split(Separator);
            return parts.Length == EndpointParts && parts.All(p => !string.IsNullOrWhiteSpace(p)) ? ResourceType.Endpoint : ResourceType.FrontendAction;
        }

        /// <summary>
        /// The id of the copy for one organization: a GUID made from the organization and the resource, so two saves at the
        /// same moment insert the same id and the second one is refused by Mongo (never a duplicate copy).
        /// </summary>
        public static string PermissionId(string organizationId, string resource)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"function-permission\n{organizationId}\n{resource}"));
            var bytes = hash[..16];
            bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50);
            bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
            return new Guid(bytes).ToString();
        }

        /// <summary>
        /// An organization id that may name a field path (<c>Permissions.&lt;id&gt;</c> of a user): no dot, no <c>$</c>, not
        /// blank, at most 128 characters.
        /// </summary>
        public static bool IsSafeOrganizationId(string? organizationId)
            => !string.IsNullOrWhiteSpace(organizationId) && organizationId.Length <= 128 && !organizationId.Contains('.') && !organizationId.Contains('$');
    }
}
