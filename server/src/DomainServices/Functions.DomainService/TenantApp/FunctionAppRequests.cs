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

    /// <summary>DryRun defaults to true; SwitchRuntime true also issues the tenant logins.</summary>
    public sealed record MigrateFunctionsRequest(bool? DryRun, bool? SwitchRuntime);

    /// <summary>Reads a contract body (pods and service calls); a body of the wrong shape is a 400 (the sender drops it).</summary>
    public static class FunctionAppJson
    {
        private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

        public static T Read<T>(JsonElement body) where T : class
        {
            try
            {
                return body.Deserialize<T>(Options) ?? throw FunctionAppException.BadRequest("The body is empty.");
            }
            catch (JsonException)
            {
                throw FunctionAppException.BadRequest("The body does not match the contract.");
            }
        }
    }
}
