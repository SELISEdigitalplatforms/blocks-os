using System.Text.Json;
using System.Text.Json.Nodes;
using Functions.DomainService.TenantApp.Actions;

namespace Functions.DomainService.TenantApp.Workspace
{
    /// <summary>
    /// Strict checks of the settings files at save, the same shape the builder takes (blocks-functions
    /// <c>packages/contracts/src/build.ts</c>: <c>functionSchema</c>, <c>middlewareSchema</c>), plus the OS-only
    /// <c>actions</c>. <c>access</c> is checked by <see cref="WorkspaceAccessRules"/>. An unknown field is refused here, so the build never fails on it later.
    /// One list entry per field: a new field is one new line.
    /// </summary>
    public static class WorkspaceSettingsRules
    {
        private const int MaxNameChars = 128;
        private const int MaxListItems = 500;
        private const int MaxCronChars = 128;
        private const int CronFields = 5;
        private const string MatchField = "match";

        private static readonly HashSet<string> Visibilities = new(StringComparer.Ordinal) { "public", "signed-in", "private" };
        private static readonly HashSet<string> Triggers = new(StringComparer.Ordinal) { "http", "action", "schedule", "websocket" };
        private static readonly HashSet<string> Methods = new(StringComparer.Ordinal) { "GET", "POST", "PUT", "PATCH", "DELETE", "HEAD" };
        private static readonly HashSet<string> Phases = new(StringComparer.Ordinal) { "before", "after", "error" };
        private static readonly HashSet<string> InvalidTokenModes = new(StringComparer.Ordinal) { "refuse", AnonymousMode };
        private const string InvalidTokenField = "invalidToken";
        private const string AnonymousMode = "anonymous";

        /// <summary>
        /// Why <c>invalidToken: "anonymous"</c> is refused off a public function (blocks-functions contracts
        /// <c>ANONYMOUS_NEEDS_PUBLIC</c>): a private function always needs a valid token.
        /// </summary>
        public const string AnonymousNeedsPublicProblem = "invalidToken anonymous needs visibility public. Fix: set visibility to public, or remove invalidToken.";

        /// <summary>Old middleware match keys (before 2026-12): refused with how to fix.</summary>
        private static readonly HashSet<string> LegacyMatchKeys = new(StringComparer.Ordinal) { "triggers", "access", "environments", "roles", "routes", "methods" };

        private const string MatchFix = "Fix: middleware match takes only functions { include, exclude } and tags { any, all, none }; give the functions tags and match by tags.";

        /// <summary>The parts of each match field.</summary>
        private static readonly Dictionary<string, HashSet<string>> MatchParts = new(StringComparer.Ordinal)
        {
            ["functions"] = new(StringComparer.Ordinal) { "include", "exclude" },
            ["tags"] = new(StringComparer.Ordinal) { "any", "all", "none" },
        };

        private static readonly Dictionary<string, Func<JsonNode?, string?>> FunctionFields = new(StringComparer.Ordinal)
        {
            ["name"] = n => IsText(n, MaxNameChars) ? null : "name is a text of at most 128 characters.",
            ["visibility"] = n => IsOneOf(n, Visibilities) ? null : "visibility is public, signed-in or private.",
            [WorkspaceAccessRules.AccessField] = WorkspaceAccessRules.Problem,
            ["triggers"] = n => IsList(n, Triggers.Count, v => IsOneOf(v, Triggers)) ? null : "triggers lists http, action, schedule and/or websocket.",
            ["routes"] = n => IsList(n, 50, IsRoute) ? null : "routes is a list of at most 50 { method, path }: method GET, POST, PUT, PATCH, DELETE or HEAD; path at most 256 characters.",
            ["schedules"] = n => IsList(n, 5, IsSchedule) ? null : "schedules is a list of at most 5 { cron, payload? }; cron has 5 fields (UTC).",
            ["tags"] = n => IsList(n, 20, v => IsText(v, 64)) ? null : "tags is a list of at most 20 texts of at most 64 characters.",
            ["skipMiddleware"] = n => IsList(n, 100, v => IsText(v, MaxNameChars)) ? null : "skipMiddleware is a list of at most 100 middleware names.",
            [WorkspaceSettings.ActionsField] = n => IsList(n, 100, IsActionName) ? null : "actions is a list of at most 100 Action names; " + ActionNameRules.Problem + ".",
            ["bodyLimitBytes"] = n => IsInt(n, 1, int.MaxValue) ? null : "bodyLimitBytes is a positive whole number.",
            ["rateLimitPerMinute"] = n => IsInt(n, 1, int.MaxValue) ? null : "rateLimitPerMinute is a positive whole number.",
            [InvalidTokenField] = n => IsOneOf(n, InvalidTokenModes) ? null : "invalidToken is refuse or anonymous.",
            ["allowImpersonatedToken"] = n => IsBool(n) ? null : "allowImpersonatedToken is true or false.",
            ["schema"] = _ => null,
        };

        private static readonly Dictionary<string, Func<JsonNode?, string?>> MiddlewareFields = new(StringComparer.Ordinal)
        {
            ["name"] = n => IsText(n, MaxNameChars) ? null : "name is a text of at most 128 characters.",
            // The build contract takes a whole number (z.number().int()); 1.5 would pass a plain number check and fail the build.
            ["order"] = n => IsInt(n, int.MinValue, int.MaxValue) ? null : "order is a whole number.",
            ["phases"] = n => IsList(n, Phases.Count, v => IsOneOf(v, Phases)) && n!.AsArray().Count > 0 ? null : "phases lists before, after and/or error.",
            [MatchField] = MatchProblem,
        };

        /// <summary>Why a function settings object cannot be saved, or null.</summary>
        public static string? FunctionProblem(JsonObject settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            return FieldsProblem(settings, FunctionFields, "function") ?? WorkspaceAccessRules.VisibilityProblem(settings) ?? InvalidTokenProblem(settings);
        }

        /// <summary>A bad token may make a call anonymous only on a public function (visibility defaults to private).</summary>
        private static string? InvalidTokenProblem(JsonObject settings)
            => IsValue(settings[InvalidTokenField], AnonymousMode) && !IsValue(settings["visibility"], "public") ? AnonymousNeedsPublicProblem : null;

        private static bool IsBool(JsonNode? node)
            => node is JsonValue value && value.GetValueKind() is JsonValueKind.True or JsonValueKind.False;

        private static bool IsValue(JsonNode? node, string expected)
            => node is JsonValue value && value.GetValueKind() == JsonValueKind.String && value.GetValue<string>() == expected;

        /// <summary>Why a middleware settings object cannot be saved, or null. order and phases are required.</summary>
        public static string? MiddlewareProblem(JsonObject settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            if (!settings.ContainsKey("order")) return "order is a whole number.";
            if (!settings.ContainsKey("phases")) return "phases lists before, after and/or error.";
            return FieldsProblem(settings, MiddlewareFields, "middleware");
        }

        private static string? FieldsProblem(JsonObject settings, Dictionary<string, Func<JsonNode?, string?>> fields, string kind)
        {
            foreach (var (key, value) in settings)
            {
                if (fields.TryGetValue(key, out var check))
                {
                    var problem = check(value);
                    if (problem is not null) return problem;
                    continue;
                }
                if (kind == "middleware" && LegacyMatchKeys.Contains(key)) return $"{key} is no longer supported. {MatchFix}";
                return $"Unknown field '{key}' in a {kind} settings file. Allowed: {string.Join(", ", fields.Keys)}.";
            }
            return null;
        }

        private static string? MatchProblem(JsonNode? node)
        {
            if (node is not JsonObject match) return "match is an object.";
            foreach (var (key, value) in match)
            {
                if (LegacyMatchKeys.Contains(key)) return $"match.{key} is no longer supported. {MatchFix}";
                if (!MatchParts.TryGetValue(key, out var parts)) return $"match.{key} is not known. {MatchFix}";
                if (!IsNamesObject(value, parts)) return $"match.{key} takes only {string.Join(", ", parts)}, each a list of names. {MatchFix}";
            }
            return null;
        }

        private static bool IsNamesObject(JsonNode? node, HashSet<string> parts)
            => node is JsonObject value && value.All(p => parts.Contains(p.Key) && IsList(p.Value, MaxListItems, v => IsText(v, MaxNameChars)));

        private static bool IsRoute(JsonNode? node)
            => node is JsonObject route && route.Count == 2 && IsOneOf(route["method"], Methods) && IsText(route["path"], 256);

        private static bool IsSchedule(JsonNode? node)
        {
            if (node is not JsonObject schedule || schedule.Any(p => p.Key is not ("cron" or "payload"))) return false;
            return IsText(schedule["cron"], MaxCronChars) && IsCron(schedule["cron"]!.GetValue<string>());
        }

        /// <summary>Five fields of digits, letters (JAN, MON) and <c>* / , -</c>; the builder checks the values.</summary>
        internal static bool IsCron(string cron)
        {
            var fields = cron.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return fields.Length == CronFields && fields.All(f => f.All(c => char.IsAsciiLetterOrDigit(c) || c is '*' or '/' or ',' or '-'));
        }

        private static bool IsList(JsonNode? node, int max, Func<JsonNode?, bool> item)
            => node is JsonArray list && list.Count <= max && list.All(item);

        private static bool IsText(JsonNode? node, int maxChars)
            => node is JsonValue value && value.GetValueKind() == JsonValueKind.String && value.GetValue<string>().Length <= maxChars;

        private static bool IsActionName(JsonNode? node)
            => node is JsonValue value && value.GetValueKind() == JsonValueKind.String && ActionNameRules.IsValid(value.GetValue<string>());

        private static bool IsOneOf(JsonNode? node, HashSet<string> allowed)
            => node is JsonValue value && value.GetValueKind() == JsonValueKind.String && allowed.Contains(value.GetValue<string>());

        private static bool IsInt(JsonNode? node, long min, long max)
            => node is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<long>(out var number) && number >= min && number <= max;
    }
}
