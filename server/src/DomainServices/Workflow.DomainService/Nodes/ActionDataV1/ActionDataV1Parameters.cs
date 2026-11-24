namespace Workflow.DomainService.Nodes.ActionDataV1
{
    /// <summary>
    /// Parameters for the Data Action node.
    /// All operations (Get/Insert/Update/Delete) use HTTP calls to UDS GraphQL gateway.
    /// </summary>
    public class ActionDataV1Parameters
    {
        /// <summary>
        /// "rest" (any case) runs the REST mode. Any other value, or none (nodes saved before REST mode), leaves
        /// <see cref="RawQueryMode"/> to choose between Raw Query and Guided. The editor writes "graphql", "rest" or "guided".
        /// </summary>
        public string RequestMode { get; set; } = string.Empty;

        /// <summary>Kept in sync by the editor's Mode select: true for Raw Query and REST, false for Guided.</summary>
        public bool RawQueryMode { get; set; } = false;

        public string RawQuery { get; set; } = string.Empty;

        /// <summary>REST mode: GET, POST, PATCH, PUT or DELETE (any case).</summary>
        public string RestMethod { get; set; } = "GET";

        /// <summary>REST mode: the path after the gateway address, e.g. <c>/Orders/{{$json.id}}</c>.</summary>
        public string RestPath { get; set; } = string.Empty;

        /// <summary>REST mode: query parameter names and values, in the order sent; both may hold <c>{{…}}</c>.</summary>
        public Dictionary<string, string> RestQueryParams { get; set; } = new Dictionary<string, string>();

        /// <summary>REST mode: a JSON template, sent for every method but GET when it is not blank.</summary>
        public string RestBody { get; set; } = string.Empty;
        /// <summary>
        /// The collection/schema name to operate on (e.g., "Tasks")
        /// </summary>
        public string CollectionName { get; set; } = string.Empty;

        /// <summary>
        /// The schema display name
        /// </summary>
        public string SchemaName { get; set; } = string.Empty;

        /// <summary>
        /// Authentication type: "clientCredential" or "blocksAuthentication"
        /// </summary>
        public string AuthenticationType { get; set; } = string.Empty;

        /// <summary>
        /// Client ID for authentication (selected from IDP client credentials dropdown)
        /// </summary>
        public string ClientId { get; set; } = string.Empty;

        /// <summary>
        /// Legacy: older workflows saved the secret here. Ignored; the secret is read from IAM by <see cref="ClientId"/>.
        /// </summary>
        public string ClientSecret { get; set; } = string.Empty;

        /// <summary>
        /// The action type: "getData", "insertData", "updateData", "deleteData"
        /// </summary>
        public string ActionType { get; set; } = string.Empty;

        /// <summary>
        /// Filter criteria for Get/Update/Delete operations (JSON string)
        /// </summary>
        public Dictionary<string, string> Filter { get; set; } = new Dictionary<string, string>();

        /// <summary>
        /// Field mapping for Insert/Update operations.
        /// Keys are field names, values are expressions or literal values.
        /// </summary>
        public Dictionary<string, string> FieldMapping { get; set; } = new Dictionary<string, string>();

        /// <summary>
        /// Fields to fetch for getData operations.
        /// Keys are field names, values are field types (for FE display).
        /// When empty, only _id is fetched.
        /// </summary>
        public List<string>? GetFields { get; set; }

        public List<SchemaField>? SchemaFields { get; set; } = new List<SchemaField>();
    }

    public class SchemaField
    {
        public string Description { get; set; } = "";
        public bool IsArray { get; set; } = false;
        public string Name { get; set; } = "";
        public string Type { get; set; } = "";
        public List<SchemaField>? Fields { get; set; }
    }


    public class ActionDataGraphqlResponse
    {
        public bool Acknowledged { get; set; }
        public int TotalImpactedData { get; set; }
        public string? ItemId { get; set; }
        public string? Message { get; set; }
    }
}
