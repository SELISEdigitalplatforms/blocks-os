using Newtonsoft.Json.Linq;

namespace Workflow.DomainService.Nodes.ActionHttpRequestV1
{
    public class ActionHttpRequestV1Parameters
    {
        public string HttpMethod { get; set; } = "GET";
        public string Url { get; set; } = string.Empty;

        public bool HaveQueryParameters { get; set; } = false;
        public Dictionary<string, string> QueryParameters { get; set; } = new Dictionary<string, string>();

        public bool HaveHeaders { get; set; } = false;
        public Dictionary<string, string> Headers { get; set; } = new();

        /// <summary>
        /// Authentication mode: <c>blocksAuthentication</c> (delegated token) or
        /// <c>clientCredential</c>. Empty means do not add an Authorization header.
        /// </summary>
        public string AuthenticationType { get; set; } = string.Empty;

        /// <summary>
        /// Client ID when <see cref="AuthenticationType"/> is <c>clientCredential</c>.
        /// </summary>
        public string ClientId { get; set; } = string.Empty;

        /// <summary>
        /// Legacy: older workflows saved the secret here. Ignored; the secret is read from IAM by <see cref="ClientId"/>.
        /// </summary>
        public string ClientSecret { get; set; } = string.Empty;

        /// <summary>
        /// Legacy switch from saved workflows. Treated as <c>blocksAuthentication</c>
        /// when <see cref="AuthenticationType"/> is empty.
        /// </summary>
        public bool UseBlocksAuthorization { get; set; } = false;

        public bool HaveBody { get; set; } = false;

        /// <summary>
        /// How <see cref="Body"/> is sent. A missing, empty, non-string or unknown saved value reads as
        /// <see cref="HttpBodyContentType.Json"/> (see <see cref="HttpBodyContentTypeConverter"/>).
        /// </summary>
        public HttpBodyContentType BodyContentType { get; set; } = HttpBodyContentType.Json;

        /// <summary>
        /// The one body parameter for every type. Its shape depends on <see cref="BodyContentType"/>: text for
        /// JSON, text, XML, HTML and both binary types; an object of fields for form URL-encoded; a list of
        /// <c>{ key, type, value }</c> parts for multipart. Read as a JSON value so any shape loads; the step
        /// checks the shape before it sends anything.
        /// </summary>
        public JToken? Body { get; set; }
    }
}

