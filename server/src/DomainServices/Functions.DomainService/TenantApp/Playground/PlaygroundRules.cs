using System.Text;

namespace Functions.DomainService.TenantApp.Playground
{
    /// <summary>Values the Playground accepts for the kind of a saved request.</summary>
    public static class PlaygroundKinds
    {
        public const string Http = "http";
        public const string Action = "action";
        public const string Schedule = "schedule";
        public const string WebSocket = "websocket";
    }

    /// <summary>Limits of the Playground store.</summary>
    public static class PlaygroundLimits
    {
        public const int MaxRequests = 200;
        public const int MaxFolders = 50;
        public const int MaxNameChars = 120;
        public const int MaxPathChars = 2048;
        public const int MaxBodyBytes = 256 * 1024;
        public const int MaxListItems = 50;
        public const int MaxKeyChars = 256;
        public const int MaxValueBytes = 8 * 1024;
    }

    /// <summary>
    /// Checks and cleans a saved request before it is stored. Secrets are never stored: auth headers, cookies, the project key and bearer values are
    /// dropped silently (not an error); everything else that is wrong answers 400 with a plain message.
    /// </summary>
    public static class PlaygroundRules
    {
        private const string BearerPrefix = "Bearer ";

        private static readonly HashSet<string> Kinds = new(StringComparer.Ordinal)
            { PlaygroundKinds.Http, PlaygroundKinds.Action, PlaygroundKinds.Schedule, PlaygroundKinds.WebSocket };
        private static readonly HashSet<string> Methods = new(StringComparer.Ordinal) { "GET", "POST", "PUT", "PATCH", "DELETE", "HEAD" };
        private static readonly HashSet<string> BodyModes = new(StringComparer.Ordinal) { "none", "json", "form", "urlencoded", "text" };
        private static readonly HashSet<string> AuthModes = new(StringComparer.Ordinal) { "cookie", "none", "bearer" };

        private static readonly HashSet<string> SecretRequestHeaders = new(StringComparer.OrdinalIgnoreCase)
            { "Authorization", "Proxy-Authorization", "Cookie", "Set-Cookie", "x-blocks-key" };

        public static string CleanName(string? name)
        {
            var clean = (name ?? string.Empty).Trim();
            if (clean.Length is 0 or > PlaygroundLimits.MaxNameChars)
                throw FunctionAppException.BadRequest($"The name must have 1 to {PlaygroundLimits.MaxNameChars} characters.");
            return clean;
        }

        /// <summary>Checks the input and writes the cleaned values back into it (name trimmed, secrets dropped, defaults set).</summary>
        public static void Clean(SavedRequestInput input)
        {
            input.Name = CleanName(input.Name);
            RequireOneOf(input.Kind, Kinds, "kind");
            // The method only matters for http; other kinds keep a harmless GET.
            if (input.Kind == PlaygroundKinds.Http) RequireOneOf(input.Method, Methods, "method");
            else input.Method = "GET";
            RequireOneOf(input.BodyMode, BodyModes, "bodyMode");
            RequireOneOf(input.AuthMode, AuthModes, "authMode");
            input.Path ??= string.Empty;
            if (input.Path.Length > PlaygroundLimits.MaxPathChars) throw FunctionAppException.BadRequest($"The path is at most {PlaygroundLimits.MaxPathChars} characters.");
            input.Body ??= string.Empty;
            if (Bytes(input.Body) > PlaygroundLimits.MaxBodyBytes) throw FunctionAppException.BadRequest("The body is at most 256 KB.");

            input.Params = CleanList(input.Params, "params", dropSecretNames: false);
            input.Headers = CleanList(input.Headers, "headers", dropSecretNames: true);
            input.FormFields = CleanList(input.FormFields, "form fields", dropSecretNames: false);
        }

        private static int Bytes(string text) => Encoding.UTF8.GetByteCount(text);

        private static void RequireOneOf(string? value, HashSet<string> allowed, string field)
        {
            if (value is null || !allowed.Contains(value))
                throw FunctionAppException.BadRequest($"{field} must be one of: {string.Join(", ", allowed.Order(StringComparer.Ordinal))}.");
        }

        private static void RequireListSize(int count, string what)
        {
            if (count > PlaygroundLimits.MaxListItems) throw FunctionAppException.BadRequest($"At most {PlaygroundLimits.MaxListItems} {what}.");
        }

        private static List<KeyValue> CleanList(List<KeyValue>? items, string what, bool dropSecretNames)
        {
            var list = (items ?? [])
                .Where(i => i is not null && !IsSecret(i, dropSecretNames))
                .ToList();
            RequireListSize(list.Count, what);
            CheckKeyValues(list);
            return list;
        }

        private static bool IsSecret(KeyValue item, bool checkName)
        {
            var value = item.Value ?? string.Empty;
            return value.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase)
                || (checkName && SecretRequestHeaders.Contains((item.Name ?? string.Empty).Trim()));
        }

        private static void CheckKeyValues(List<KeyValue> items)
        {
            foreach (var item in items)
            {
                item.Name ??= string.Empty;
                item.Value ??= string.Empty;
                if (item.Name.Length > PlaygroundLimits.MaxKeyChars) throw FunctionAppException.BadRequest($"A name is at most {PlaygroundLimits.MaxKeyChars} characters.");
                if (Bytes(item.Value) > PlaygroundLimits.MaxValueBytes) throw FunctionAppException.BadRequest("A value is at most 8 KB.");
            }
        }
    }
}
