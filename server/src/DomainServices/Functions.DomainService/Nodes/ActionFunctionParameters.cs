namespace Functions.DomainService.Nodes
{
    /// <summary>
    /// Node-editor parameters for the "function" action step (v3: an HTTP call to the Function App Gateway). Steps saved
    /// as v1/v2 keep loading: they hold only <see cref="FunctionId"/>, <see cref="InputMode"/> and
    /// <see cref="InputExpression"/>, which mean the same here (a POST to the function by its id with that body).
    /// </summary>
    public class ActionFunctionParameters
    {
        public string FunctionId { get; set; } = string.Empty;

        /// <summary>A declared route of the function as <c>"METHOD /path"</c> (e.g. <c>"GET /orders/:id"</c>); empty = call by id.</summary>
        public string Route { get; set; } = string.Empty;

        /// <summary>Method of a call by id (a route brings its own). Default POST.</summary>
        public string Method { get; set; } = "POST";

        /// <summary>Values of the route's <c>:name</c> parts (and <c>*</c>); <c>{{…}}</c> allowed.</summary>
        public Dictionary<string, string> PathParameters { get; set; } = [];

        public Dictionary<string, string> QueryParameters { get; set; } = [];

        /// <summary>Extra headers; x-blocks-key, Authorization and other platform headers are refused.</summary>
        public Dictionary<string, string> Headers { get; set; } = [];

        /// <summary>
        /// The body: <c>"item"</c> (default) sends the input item as JSON, <c>"expression"</c> sends
        /// <see cref="InputExpression"/>, <c>"none"</c> sends no body. GET and HEAD never send one.
        /// </summary>
        public string InputMode { get; set; } = FunctionCallRequestBuilder.BodyFromItem;

        public string InputExpression { get; set; } = string.Empty;

        /// <summary>"Wait up to" in seconds: 1 to <see cref="FunctionCallRequestBuilder.MaxTimeoutSeconds"/>; null = the default.</summary>
        public int? TimeoutSeconds { get; set; }

        /// <summary>
        /// Which token goes as Bearer: <c>""</c> (default) = the run's user token, or none when no user started the run;
        /// <c>"clientCredential"</c> = a token of the client in <see cref="ClientId"/> (for runs started by an event or a schedule).
        /// </summary>
        public string AuthenticationType { get; set; } = string.Empty;

        /// <summary>The IAM client credential id used when <see cref="AuthenticationType"/> is <c>"clientCredential"</c>.</summary>
        public string ClientId { get; set; } = string.Empty;

        /// <summary>Ignored (an old v1 setting); kept so a workflow saved with it keeps loading.</summary>
        public int? WaitTimeoutSec { get; set; }
    }
}
