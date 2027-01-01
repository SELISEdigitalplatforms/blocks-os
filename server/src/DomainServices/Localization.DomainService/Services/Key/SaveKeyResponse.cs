using Localization.DomainService.Shared;

namespace Localization.DomainService.Services
{
    /// <summary>
    /// The result of Key/Save: an <see cref="ApiResponse"/> with the outcome of the publish it asked for.
    /// </summary>
    public class SaveKeyResponse : ApiResponse
    {
        /// <summary>The code of <see cref="PublishErrorCode"/> when a publish event could not be sent.</summary>
        public const string PublishNotQueued = "PUBLISH_NOT_QUEUED";

        public const string SaveFailedMessage = "The key could not be saved. Try again.";

        public SaveKeyResponse()
        {
        }

        public SaveKeyResponse(string errorMessage, IEnumerable<FluentValidation.Results.ValidationFailure>? validationErrors = null)
            : base(errorMessage, validationErrors?.ToList()!)
        {
        }

        /// <summary>
        /// Null when no publish was asked for or every publish event was sent; <see cref="PublishNotQueued"/> when a send
        /// failed. The key and its timeline entry are stored either way.
        /// </summary>
        public string? PublishErrorCode { get; set; }

        /// <summary>
        /// True when the save was refused because the key changed after <see cref="Key.ExpectedLastUpdateDate"/>. The
        /// controller answers 409 with <see cref="KeyConcurrency.ConflictResponse"/>; never serialized.
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore]
        [Newtonsoft.Json.JsonIgnore]
        public bool KeyChanged { get; set; }

        internal static SaveKeyResponse Conflict() => new(string.Empty) { KeyChanged = true };
    }
}
