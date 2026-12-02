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
            "import type { FnMiddleware } from '@seliseblocks/client/functions';\n" +
            "\n" +
            "/** Runs before every function. It only logs. Change it, or add more files in middleware/ (sub folders are fine). */\n" +
            "export default {\n" +
            "  async before(_input, ctx, next) {\n" +
            "    ctx.log.info('middleware', { functionId: ctx.functionId });\n" +
            "    return next();\n" +
            "  },\n" +
            "} satisfies FnMiddleware;\n";

        public const string Lib =
            "import type { FnLog } from '@seliseblocks/client/functions';\n" +
            "\n" +
            "/** Shared code lives in lib/. Import it from any file with `@lib/index`. */\n" +
            "export function logInfo(log: FnLog, message: string, data?: Record<string, unknown>): void {\n" +
            "  log.info(message, data);\n" +
            "}\n";

        public const string Init =
            "import type { InitHooks } from '@seliseblocks/client/functions';\n" +
            "\n" +
            "/** onStart runs once before the app is ready; onStop runs on shutdown after the last request. They only log. */\n" +
            "export default {\n" +
            "  async onStart(ctx) {\n" +
            "    ctx.log.info('init: start');\n" +
            "  },\n" +
            "  async onStop(ctx) {\n" +
            "    ctx.log.info('init: stop');\n" +
            "  },\n" +
            "} satisfies InitHooks;\n";

        /// <summary>Path → content of the default files.</summary>
        public static IReadOnlyDictionary<string, string> Files { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [MiddlewarePath] = Middleware,
            [LibPath] = Lib,
            [WorkspacePathRules.InitFile] = Init,
        };
    }
}
