import type { MiddlewarePhase } from "@/modules/logic/function-app/types/settings.types";

/** Starters of a new function file (TypeScript, typed with the `@seliseblocks/client/functions` SDK). */
export const FUNCTION_TEMPLATES = [
  {
    id: "minimal",
    titleKey: "TEMPLATES.MINIMAL",
    descriptionKey: "TEMPLATES.MINIMAL_DESCRIPTION",
    code: `import type { FnHandler } from "@seliseblocks/client/functions";

const handler: FnHandler = async (input, ctx) => {
  ctx.log.info("called", { method: ctx.request.method, path: ctx.request.path });
  return { ok: true, input };
};
export default handler;
`,
  },
  {
    id: "echo",
    titleKey: "TEMPLATES.ECHO",
    descriptionKey: "TEMPLATES.ECHO_DESCRIPTION",
    code: `import type { FnHandler } from "@seliseblocks/client/functions";

const handler: FnHandler = async (input, ctx) => ({
  method: ctx.request.method,
  path: ctx.request.path,
  query: ctx.request.query,
  body: input,
  caller: { userId: ctx.user?.sub ?? null },
});
export default handler;
`,
  },
  {
    id: "fetch",
    titleKey: "TEMPLATES.FETCH",
    descriptionKey: "TEMPLATES.FETCH_DESCRIPTION",
    code: `import type { FnHandler } from "@seliseblocks/client/functions";

const handler: FnHandler = async (_input, ctx) => {
  const response = await fetch("https://api.example.com/items?limit=10");
  if (!response.ok) {
    ctx.log.warn("upstream failed", { status: response.status });
    ctx.throwError(502, "UPSTREAM_FAILED", "The other service did not answer.", "Try again later.");
  }
  const items: { id: string; name: string }[] = await response.json();
  return items.map((item) => ({ id: item.id, label: item.name }));
};
export default handler;
`,
  },
  {
    id: "database",
    titleKey: "TEMPLATES.DATABASE",
    descriptionKey: "TEMPLATES.DATABASE_DESCRIPTION",
    code: `import type { FnHandler } from "@seliseblocks/client/functions";

const handler: FnHandler = async (_input, ctx) => {
  const items = await ctx.db.collection("items").find({}, { limit: 20 });
  return { items };
};
export default handler;
`,
  },
] as const;

export type FunctionTemplateId = (typeof FUNCTION_TEMPLATES)[number]["id"];

const HOOKS: Record<MiddlewarePhase, (name: string) => string> = {
  before: (name) => `  before: (_input, ctx, next) => {
    ctx.log.info("${name}", { path: ctx.request.path });
    next();
  },`,
  after: () => `  after: (result) => result,`,
  error: (name) => `  error: (error, _input, ctx) => {
    ctx.log.error("${name}", { error: String(error) });
  },`,
};

export const middlewareTemplate = (name: string, phases: readonly MiddlewarePhase[]) => {
  const camel = name
    .split(/[-_]/)
    .filter(Boolean)
    .map((part, index) => (index === 0 ? part : part.charAt(0).toUpperCase() + part.slice(1)))
    .join("");
  const id = camel || "middleware";
  return `import type { FnMiddleware } from "@seliseblocks/client/functions";

// Runs in phase: ${phases.join(", ")}. Pick the functions it runs for in its settings.
// In before: call next() to go on, or return without it to answer right away.
const ${id}: FnMiddleware = {
${phases.map((phase) => HOOKS[phase](name)).join("\n")}
};
export default ${id};
`;
};

export const LIB_TEMPLATE = `// Shared code. Import it in a function with: import { example } from "@lib/<name>";
export function example(value: string): string {
  return value.trim();
}
`;

/**
 * The files every workspace starts with (server WorkspaceDefaults; blocks-functions DEFAULT_WORKSPACE_FILES). They
 * only log until someone changes them.
 */
export const DEFAULT_FILES: Readonly<Record<string, string>> = {
  "middleware/default.ts": `import type { FnMiddleware } from '@seliseblocks/client/functions';

/** Runs before every function. It only logs. Change it, or add more files in middleware/ (sub folders are fine). */
export default {
  async before(_input, ctx, next) {
    ctx.log.info('middleware', { functionId: ctx.functionId });
    return next();
  },
} satisfies FnMiddleware;
`,
  "lib/index.ts": `import type { FnLog } from '@seliseblocks/client/functions';

/** Shared code lives in lib/. Import it from any file with \`@lib/index\`. */
export function logInfo(log: FnLog, message: string, data?: Record<string, unknown>): void {
  log.info(message, data);
}
`,
  "init.ts": `import type { InitHooks } from '@seliseblocks/client/functions';

/** onStart runs once before the app is ready; onStop runs on shutdown after the last request. They only log. */
export default {
  async onStart(ctx) {
    ctx.log.info('init: start');
  },
  async onStop(ctx) {
    ctx.log.info('init: stop');
  },
} satisfies InitHooks;
`,
};
