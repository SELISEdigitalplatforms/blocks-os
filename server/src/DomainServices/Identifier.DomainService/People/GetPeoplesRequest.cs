using Blocks.Genesis;
using Identifier.DomainService.Dtos;
using MongoDB.Bson.Serialization.Attributes;

namespace Identifier.DomainService.People
{
    public class GetPeoplesRequest : BaseGetsRequest<string>
    {
        public string ProjectGroupId { get; set; }
        public List<string>? EnvironmentIds { get; set; }
        public bool? IsInvitationConfirmed { get; set; }

        /// <summary>Which field <see cref="BaseGetsRequest{T}.Filter"/> searches: "name" or "email". Null/other = all fields.</summary>
        public string? SearchField { get; set; }

        /// <summary>
        /// Only this person's rows in the group. The People detail page reads one member this way.
        /// </summary>
        /// <remarks>
        /// The page runs at project level with a plain root token, so it cannot ask IAM for the user:
        /// the root tenant guard refuses <c>GET iam/users/{id}</c> there, and rightly, because under a
        /// root token that endpoint reads every Blocks Cloud account. This filter keeps the read inside
        /// the group the project policy already checked: a user who is not a member of it gets no row.
        /// </remarks>
        public string? UserId { get; set; }
    }

    /// <summary>Fields the People list can be searched on.</summary>
    public static class PeopleSearchFields
    {
        public const string Name = "name";
        public const string Email = "email";
    }

    public class GetPeoples
    {
        public PeopleDetails peopleDetails { get; set; }
        public List<SharedEnviroment> SharedEnviroments { get; set; }

        /// <summary>
        /// What this person may do in the project pages, unioned across their environment rows.
        /// </summary>
        /// <remarks>
        /// Carried here rather than behind a per-person endpoint: the People list already reads
        /// every row this needs, so a second round trip per person bought nothing.
        /// </remarks>
        public List<string> AccessPolicies { get; set; } = [];

        /// <summary>"owner" or "contributor", derived from the rows. Never stored.</summary>
        public string Role { get; set; } = "contributor";
    }

    public class GetPeoplesResponse : BaseResponse
    {
        public bool IsOwner { get; set; }
        public List<GetPeoples> Peoples { get; set; }
        public long TotalCount { get; set; }
        public long PeoplesTotalCount { get; set; }
    }

    public class SharedEnviroment
    {
        [BsonId]
        public string ItemId { get; set; }
        public string TenantId { get; set; }
        public bool IsInvitationSent { get; set; }
        public bool IsInvitationConfirmed { get; set; }
        public bool IsCreator { get; set; }
        public string Enviroment { get; set; }

        /// <summary>
        /// The person's grants in this environment. Filled only when the caller is the project's owner, and
        /// <c>null</c> for everyone else or when the row does not have the field.
        /// </summary>
        public List<string>? FeatureGrants { get; set; }
    }
}
