using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Functions.DomainService.TenantApp.Workspace;

namespace Functions.DomainService.TenantApp.Service
{
    /// <summary>Turns a commit into the service's deploy body (BuildRequest without the fields the service fills).</summary>
    public interface IBuildRequestComposer
    {
        Task<JsonObject> ComposeAsync(string tenantId, string commitId, string buildId, CancellationToken cancellationToken = default);
    }

    /// <inheritdoc cref="IBuildRequestComposer"/>
    public sealed partial class BuildRequestComposer : IBuildRequestComposer
    {
        private readonly IWorkspaceCommitRepository _commits;
        private readonly IWorkspaceBlobRepository _blobs;
        private readonly IFunctionAppLockfileRepository _lockfiles;

        public BuildRequestComposer(IWorkspaceCommitRepository commits, IWorkspaceBlobRepository blobs, IFunctionAppLockfileRepository lockfiles)
        {
            _commits = commits;
            _blobs = blobs;
            _lockfiles = lockfiles;
        }

        [GeneratedRegex("^\\d{1,9}\\.\\d{1,9}\\.\\d{1,9}(-[0-9A-Za-z.-]{1,64})?(\\+[0-9A-Za-z.-]{1,64})?$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
        private static partial Regex ExactVersion();

        public async Task<JsonObject> ComposeAsync(string tenantId, string commitId, string buildId, CancellationToken cancellationToken = default)
        {
            var commit = await _commits.GetAsync(tenantId, commitId, cancellationToken) ?? throw FunctionAppException.NotFound("No such commit.");
            var contents = await _blobs.GetManyAsync(tenantId, commit.Files.Select(f => f.Hash), cancellationToken);
            string ContentOf(WorkspaceFileRef file) => contents.TryGetValue(file.Hash, out var text) ? text : throw FunctionAppException.Unavailable($"The content of {file.Path} is missing.");
            var byPath = commit.Files.ToDictionary(f => f.Path, ContentOf, StringComparer.Ordinal);

            var functions = new JsonArray();
            var middleware = new JsonArray();
            var files = new JsonArray();
            foreach (var path in byPath.Keys.Order(StringComparer.Ordinal))
            {
                if (WorkspacePathRules.IsSource(path)) files.Add(new JsonObject { ["path"] = path, ["content"] = byPath[path] });
                if (WorkspacePathRules.FunctionIdOf(path) is { } id)
                    functions.Add(WorkspaceSettings.FunctionEntry(id, path, byPath.GetValueOrDefault(WorkspacePathRules.FunctionSettingsPath(id))));
                else if (WorkspacePathRules.MiddlewareNameOf(path) is { } name)
                    middleware.Add(WorkspaceSettings.MiddlewareEntry(name, path, byPath.GetValueOrDefault(WorkspacePathRules.MiddlewareSettingsPath(name))));
            }
            if (functions.Count == 0) throw FunctionAppException.BadRequest("The commit has no function (functions/<id>.ts).");

            var workspace = new JsonObject { ["files"] = files, ["packages"] = PackagesOf(byPath.GetValueOrDefault(WorkspacePathRules.PackageJson)) };
            var lockfile = await _lockfiles.GetAsync(tenantId, cancellationToken);
            if (!string.IsNullOrEmpty(lockfile)) workspace["lockfile"] = lockfile;

            var request = new JsonObject
            {
                ["buildId"] = buildId,
                ["tenantId"] = tenantId,
                ["commitId"] = commitId,
                ["mode"] = "deploy",
                ["workspace"] = workspace,
                ["functions"] = functions,
                ["middleware"] = middleware,
            };
            if (ActionsOf(byPath.GetValueOrDefault(WorkspacePathRules.ActionsFile)) is { } actions) request["actions"] = actions;
            return request;
        }

        /// <summary>
        /// The declared workflow actions (<c>.blocks/actions.json</c>, a JSON array), or null without the file. The
        /// service checks each entry (name, payload types) and refuses the deploy with the reason.
        /// </summary>
        internal static JsonArray? ActionsOf(string? actionsJson)
        {
            if (string.IsNullOrWhiteSpace(actionsJson)) return null;
            try
            {
                return JsonNode.Parse(actionsJson) as JsonArray ?? throw new JsonException();
            }
            catch (JsonException)
            {
                throw FunctionAppException.BadRequest(".blocks/actions.json must be a JSON array of { name, label?, payload }.");
            }
        }

        /// <summary>dependencies + devDependencies of package.json (dependencies win); every version must be exact.</summary>
        internal static JsonObject PackagesOf(string? packageJson)
        {
            var packages = new JsonObject();
            if (string.IsNullOrWhiteSpace(packageJson)) return packages;
            JsonObject root;
            try
            {
                root = JsonNode.Parse(packageJson) as JsonObject ?? throw new JsonException();
            }
            catch (JsonException)
            {
                throw FunctionAppException.BadRequest("package.json is not a JSON object.");
            }

            var ranges = new List<string>();
            foreach (var section in new[] { "devDependencies", "dependencies" })
            {
                if (root[section] is not JsonObject dependencies) continue;
                foreach (var (name, value) in dependencies)
                {
                    var version = value?.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : string.Empty;
                    if (IsExact(version)) packages[name] = version;
                    else ranges.Add($"{name}@{version}");
                }
            }
            if (ranges.Count > 0) throw FunctionAppException.BadRequest("Use exact package versions (no ranges, git or URLs): " + string.Join(", ", ranges.Take(20)));
            return packages;
        }

        private static bool IsExact(string version)
        {
            try
            {
                return ExactVersion().IsMatch(version);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }
    }
}
