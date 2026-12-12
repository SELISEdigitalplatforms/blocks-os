using System.Text.Json.Serialization;

namespace Functions.DomainService.TenantApp
{
    // Request bodies of the Function App management endpoints (the UI).

    public sealed record SaveWorkspaceFileRequest(string Path, string Content, [property: JsonRequired] long ExpectedVersion);

    public sealed record CommitWorkspaceRequest(string? Message, [property: JsonRequired] long ExpectedVersion);

    public sealed record RestoreWorkspaceRequest(string CommitId, string? Path, [property: JsonRequired] long ExpectedVersion);

    /// <summary>A settings change; <paramref name="ExpectedVersion"/> (optional) = the version it was based on: a newer one answers 409 FN_CONFLICT.</summary>
    public sealed record UpdateFunctionAppSettingsRequest(
        IReadOnlyDictionary<string, string>? Config, IReadOnlyList<string>? SecretNames, IReadOnlyList<string>? PausedFunctions,
        bool? WebSocketsEnabled = null, bool? WorkflowStepEnabled = null, long? ExpectedVersion = null);
}
