using MongoDB.Bson.Serialization.Attributes;

namespace Identifier.DomainService.Preference
{
    /// <summary>
    /// One user's value for one setting, in the root database's
    /// <see cref="BlocksUserPreference.CollectionName"/> collection. (UserId, Key) is unique.
    /// </summary>
    [BsonIgnoreExtraElements]
    public class BlocksUserPreference
    {
        /// <summary>The root database collection these documents live in.</summary>
        public const string CollectionName = "BlocksUserPreferences";

        [BsonId]
        public string ItemId { get; set; } = string.Empty;

        /// <summary>The IAM user's id (the token's <c>sub</c>).</summary>
        public string UserId { get; set; } = string.Empty;

        /// <summary>A <see cref="BlocksUserPreferenceKeys"/> key, e.g. <c>sidebar-layout</c>.</summary>
        public string Key { get; set; } = string.Empty;

        /// <summary>The JSON document as the client sent it; the client owns its shape.</summary>
        public string Value { get; set; } = string.Empty;

        public DateTime CreateDate { get; set; }

        public DateTime LastUpdatedDate { get; set; }
    }
}
