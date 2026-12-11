using System.Text.Json.Serialization;
using MongoDB.Bson.Serialization.Attributes;

namespace Functions.DomainService.TenantApp.Playground
{
    // Functions Playground: requests saved and shared by the team of the project (tenant collection
    // FunctionAppSavedRequests). Folders and requests share the collection; DocType tells them apart.
    // The entities are also the answer shapes (camelCase JSON); TenantId and DocType stay inside.

    /// <summary>Values of <see cref="Folder.DocType"/>.</summary>
    public static class SavedDocTypes
    {
        public const string Folder = "folder";
        public const string Request = "request";
    }

    public sealed class KeyValue
    {
        public string Name { get; set; } = string.Empty;
        public string Value { get; set; } = string.Empty;
        public bool Enabled { get; set; } = true;
    }

    [BsonIgnoreExtraElements]
    public sealed class Folder
    {
        [BsonId] public string Id { get; set; } = string.Empty;
        [JsonIgnore] public string TenantId { get; set; } = string.Empty;
        [JsonIgnore] public string DocType { get; set; } = SavedDocTypes.Folder;
        public string Name { get; set; } = string.Empty;
        public int Version { get; set; } = 1;
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public string UpdatedBy { get; set; } = string.Empty;
        public DateTime UpdatedAt { get; set; }
    }

    /// <summary>
    /// What the client sends to save a request: only what a curl command holds (method, address, query, headers, body) plus name and
    /// folder. Never a token, a response, tests or history; authMode is only a mode.
    /// </summary>
    public class SavedRequestInput
    {
        public string Name { get; set; } = string.Empty;
        public string? FolderId { get; set; }
        public string Kind { get; set; } = PlaygroundKinds.Http;
        public string? FunctionId { get; set; }
        public string Method { get; set; } = "GET";
        public string Path { get; set; } = string.Empty;
        public List<KeyValue> Params { get; set; } = [];
        public List<KeyValue> Headers { get; set; } = [];
        public string BodyMode { get; set; } = "none";
        public string Body { get; set; } = string.Empty;
        public List<KeyValue> FormFields { get; set; } = [];
        public string AuthMode { get; set; } = "none";
        public string? ActionName { get; set; }
        public int? ScheduleIndex { get; set; }
    }

    /// <summary>The body of a request update: the request plus the version the client saw.</summary>
    public sealed class SavedRequestUpdate : SavedRequestInput
    {
        public int ExpectedVersion { get; set; }
    }

    [BsonIgnoreExtraElements]
    public sealed class SavedRequest : SavedRequestInput
    {
        [BsonId] public string Id { get; set; } = string.Empty;
        [JsonIgnore] public string TenantId { get; set; } = string.Empty;
        [JsonIgnore] public string DocType { get; set; } = SavedDocTypes.Request;
        public int Version { get; set; } = 1;
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
        public string UpdatedBy { get; set; } = string.Empty;
        public DateTime UpdatedAt { get; set; }
    }

    /// <param name="MaxRequests">Most saved requests a project may keep; the console shows "count / max".</param>
    public sealed record SavedItems(IReadOnlyList<Folder> Folders, IReadOnlyList<SavedRequest> Requests, int MaxRequests = PlaygroundLimits.MaxRequests);

    public sealed record FolderBody(string? Name, int ExpectedVersion);

    public sealed record PlaygroundActionBody(string? FunctionId, string? Action, string? Payload);

    public sealed record PlaygroundScheduleBody(string? FunctionId, int? Index);

    public sealed record PlaygroundSent(string RequestId);
}
