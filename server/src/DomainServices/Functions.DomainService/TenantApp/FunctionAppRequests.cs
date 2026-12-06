using System.Text.Json;
using System.Text.Json.Serialization;

namespace Functions.DomainService.TenantApp
{
    // Request bodies of the Function App management endpoints (the UI).

    public sealed record SaveWorkspaceFileRequest(string Path, string Content, [property: JsonRequired] long ExpectedVersion);

    public sealed record CommitWorkspaceRequest(string? Message, [property: JsonRequired] long ExpectedVersion);

    public sealed record RestoreWorkspaceRequest(string CommitId, string? Path, [property: JsonRequired] long ExpectedVersion);

    public sealed record DeployCommitRequest(string CommitId, JsonElement? Plan);

    public sealed record UpdateFunctionAppSettingsRequest(
        IReadOnlyDictionary<string, string>? Config, IReadOnlyList<string>? SecretNames, IReadOnlyList<string>? PausedFunctions,
        bool? WebSocketsEnabled = null, bool? WorkflowStepEnabled = null);
}
