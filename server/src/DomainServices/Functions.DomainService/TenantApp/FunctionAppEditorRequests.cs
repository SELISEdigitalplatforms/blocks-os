using System.Text.Json.Serialization;
using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.TenantApp
{
    // Request bodies of the Functions editor endpoints (batch changes, discard, update, restore a version, config values).

    public sealed record ApplyWorkspaceChangesRequest([property: JsonRequired] long ExpectedVersion, IReadOnlyList<WorkspaceChangeOp>? Ops);

    /// <summary>Both optional: no path = the whole working copy; no version = no check.</summary>
    public sealed record DiscardWorkspaceRequest(long? ExpectedVersion, string? Path);

    public sealed record UpdateWorkspaceRequest([property: JsonRequired] long ExpectedVersion);

    public sealed record RestoreVersionRequest(string? Message);

    /// <summary>A null value is stored as an empty text; ExpectedVersion is the settings version (409 when it moved).</summary>
    public sealed record SetConfigValueRequest(string? Value, long? ExpectedVersion);

    /// <summary>A package lockfile for the next build; <c>ExpectedSha256</c> is the stored one's hash (null when none is stored).</summary>
    public sealed record SetLockfileRequest(string? Lockfile, string? ExpectedSha256);
}
