namespace Functions.DomainService.TenantApp.Workspace
{
    /// <summary>
    /// The files every workspace starts with: a middleware, a lib file and init.ts that only log (user 2026-12-02).
    /// Same content as blocks-functions <c>DEFAULT_WORKSPACE_FILES</c> (packages/contracts); keep the two in step.
    /// </summary>
    public static class WorkspaceDefaults
    {
        public const string MiddlewarePath = "middleware/default.ts";
        public const string LibPath = "lib/index.ts";

        public const string Middleware =
            "// Default middleware. It only logs. Change it or add your own.\n" +
            "export default async function middleware(input: FnInput, ctx: FnContext, next: Next) {\n" +
            "  console.log(\"middleware\", input.method, input.path);\n" +
            "  return next();\n" +
            "}\n";

        public const string Lib =
            "// Shared code. Import it in a function with: import { log } from \"@lib/index\";\n" +
            "export function log(message: string): void {\n" +
            "  console.log(message);\n" +
            "}\n";

        public const string Init =
            "// Runs once when your functions start, before the first call. It only logs.\n" +
            "export default async function init(ctx: FnContext) {\n" +
            "  console.log(\"init\");\n" +
            "}\n";

        /// <summary>Path → content of the default files.</summary>
        public static IReadOnlyDictionary<string, string> Files { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [MiddlewarePath] = Middleware,
            [LibPath] = Lib,
            [WorkspacePathRules.InitFile] = Init,
        };
    }
}
