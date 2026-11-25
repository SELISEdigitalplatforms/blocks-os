using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Serialization;

namespace Workflow.DomainService.Nodes.ActionIamUserV2
{
    /// <summary>
    /// How the IAM User node gets its bearer token. Saved as camelCase text by the editor; the server also
    /// reads the member's index. The indexes are a contract: members are never renumbered or reordered, and
    /// a new member is only appended with the next free number.
    /// </summary>
    // (namingStrategyType, namingStrategyParameters, allowIntegerValues): integer values are allowed on
    // purpose and written out so nobody switches them off without noticing.
    [JsonConverter(typeof(StringEnumConverter), typeof(CamelCaseNamingStrategy), new object[0], true)]
    public enum IamUserAuthenticationType
    {
        ClientCredential = 0,
        BlocksAuthentication = 1,
    }

    /// <summary>
    /// The IAM User node's operation. Saved as camelCase text by the editor; the server also reads the
    /// member's index. The indexes are a contract: members are never renumbered or reordered, and a new
    /// member is only appended with the next free number.
    /// </summary>
    [JsonConverter(typeof(StringEnumConverter), typeof(CamelCaseNamingStrategy), new object[0], true)]
    public enum IamUserOperation
    {
        GetUsers = 0,
        GetUser = 1,
        CreateUser = 2,
        UpdateUser = 3,
        ActivateUser = 4,
        DeactivateUser = 5,
        AssignRoles = 6,
        RevokeAccess = 7,
    }

    /// <summary>
    /// Saved parameters of the IAM User node (v2): how to authenticate, the operation and its request
    /// payload. IAM's address comes from server configuration only, never from these parameters.
    /// </summary>
    public class ActionIamUserV2Parameters
    {
        /// <summary>
        /// Ignored. Older editors saved IAM's base URL here; the node now reads it from server configuration
        /// only (<c>IamBaseUrl</c>, else <c>FrontendRuntime:BLOCKS_IAM_BASE_URL</c>). Kept so saved nodes still read.
        /// </summary>
        public string ApiBaseUrl { get; set; } = string.Empty;

        public IamUserAuthenticationType AuthenticationType { get; set; } = IamUserAuthenticationType.ClientCredential;

        /// <summary>Client Credential only: the credential's id. The secret is never stored on the node.</summary>
        public string ClientId { get; set; } = string.Empty;

        public IamUserOperation Operation { get; set; } = IamUserOperation.GetUsers;

        /// <summary>
        /// IAM's request for the operation, as JSON template text: <c>{{…}}</c> inside a string is filled in as
        /// text, a bare <c>{{…}}</c> as a typed JSON value (a list stays a list). Filled in per item, then sent
        /// to IAM as it is, except that blank text and null values are left out. Get User's <c>userId</c> and
        /// Update User's <c>itemId</c> also name the user in the URL; Get User sends no body, only its
        /// <c>organizationId</c> as a query parameter. Blank: <c>{}</c>.
        /// </summary>
        public string Payload { get; set; } = string.Empty;
    }
}
