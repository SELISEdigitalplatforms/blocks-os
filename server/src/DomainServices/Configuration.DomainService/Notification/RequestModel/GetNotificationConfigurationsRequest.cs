using Blocks.Genesis;

namespace Configuration.DomainService.Notification.RequestModel
{
    public class GetNotificationConfigurationsRequest : BaseGetsRequest<string>
    {
        /// <summary>
        /// Query <c>includeConsoleBuiltIns</c>, default false. On page 0, a console caller (whose original tenant is the root
        /// tenant) also gets the root's built-in Console configs after its own rows (os <c>Notification/Gets</c> only; the
        /// logic area's reader ignores it). Sent by genesis-os, which subscribes to the hub methods this list returns.
        /// </summary>
        public bool IncludeConsoleBuiltIns { get; set; }
    }
}

