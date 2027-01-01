using Blocks.Genesis;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// Optimistic concurrency for Key/Save and Key/SaveKeys (shared decision D1). A save that carries
    /// <see cref="Key.ExpectedLastUpdateDate"/> is written only while the stored key's <c>LastUpdateDate</c> is still
    /// that value. The code is part of the API contract: clients branch on it.
    /// </summary>
    public static class KeyConcurrency
    {
        /// <summary>The error key of a refused save (the request field's JSON name).</summary>
        public const string Field = "expectedLastUpdateDate";

        public const string KeyChanged = "KEY_CHANGED";

        /// <summary>
        /// True when the save carries an expected date that applies: not for a new key, and not for a tag-only save,
        /// which never overwrites any other field.
        /// </summary>
        public static bool Applies(Key key)
        {
            ArgumentNullException.ThrowIfNull(key);
            return key.ExpectedLastUpdateDate.HasValue && !key.IsNewKey && key.GlossaryIdsOnly != true;
        }

        /// <summary>
        /// The value in UTC, truncated to whole milliseconds (MongoDB's precision). A value without a kind is taken
        /// as UTC, as the API's dates are.
        /// </summary>
        public static DateTime Normalize(DateTime value)
        {
            var utc = value.Kind switch
            {
                DateTimeKind.Local => value.ToUniversalTime(),
                DateTimeKind.Unspecified => DateTime.SpecifyKind(value, DateTimeKind.Utc),
                _ => value
            };
            return new DateTime(utc.Ticks - (utc.Ticks % TimeSpan.TicksPerMillisecond), DateTimeKind.Utc);
        }

        /// <summary>True when both dates are the same instant to the millisecond.</summary>
        public static bool Matches(DateTime expected, DateTime stored) => Normalize(expected) == Normalize(stored);

        /// <summary>The 409 body of a refused single save.</summary>
        public static BaseMutationResponse ConflictResponse() => new()
        {
            IsSuccess = false,
            Errors = new Dictionary<string, string> { [Field] = KeyChanged }
        };
    }
}
