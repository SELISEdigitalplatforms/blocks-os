using MongoDB.Bson.Serialization.Attributes;

namespace Identifier.DomainService.Dtos
{
    [BsonIgnoreExtraElements]
    public class GetProjectPeople
    {
        [BsonId]
        public string ItemId { get; set; }  
        public string TenantId { get; set; }
        public bool IsInvitationSent { get; set; }
        public bool IsInvitationConfirmed { get; set; }
        public bool IsCreator { get; set; }
        
        public string Enviroment { get; set; }

        /// <summary>The grants stored on this row. Unioned per person by the service.</summary>
        public List<string> AccessPolicies { get; set; } = [];

        /// <summary>The environment grants stored on this row; <c>null</c> when the row does not have the field.</summary>
        public List<string>? FeatureGrants { get; set; }

        public PeopleDetails peopleDetails { get; set; }
    }

    public record  PeopleDetails
    {
        public string? Salutation { get; set; }
        public string? FirstName { get; set; }
        public string? LastName { get; set; }
        public string? Email { get; set; }
        public string? ProfileImageUrl { get; set; }
        public string UserId { get; set; }
        public bool AllowResendActivation { get; set; }

        /// <summary>
        /// False only when an administrator deactivated the account. A pending invitee who has not
        /// activated yet is still active. Defaults to true so a person whose account was not found
        /// is not shown as deactivated.
        /// </summary>
        public bool IsActive { get; set; } = true;

        /// <summary>The account's last sign-in. Null when it has never signed in or was not found.</summary>
        public DateTime? LastLoggedInTime { get; set; }

        /// <summary>When the account was created. Null when it was not found.</summary>
        public DateTime? CreatedDate { get; set; }
    }
}
