namespace Localization.DomainService.Shared.Events
{
    public class TranslateBlocksLanguageKeysEvent
    {
        public required string MessageCoRelationId { get; set; }
        public string? ProjectKey { get; set; }
        public required string DefaultLanguage { get; set; }
        public required List<string> KeyIds { get; set; }
        public required string OperationId { get; set; }

        /// <summary>
        /// How many events the request was split into, all sharing <see cref="OperationId"/>. Above 1, only the
        /// last batch to finish sends the completion notification. Null for a single event.
        /// </summary>
        public int? BatchCount { get; set; }

        /// <summary>
        /// The 0-based position of this event among the <see cref="BatchCount"/> events of the operation; it
        /// identifies the batch, so a redelivered batch is counted once. Null for a single event, and on events
        /// queued before this property existed (those are identified by their first key ID).
        /// </summary>
        public int? BatchIndex { get; set; }
    }
}
