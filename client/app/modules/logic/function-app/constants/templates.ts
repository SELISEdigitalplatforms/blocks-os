import type { MiddlewarePhase } from "@/modules/logic/function-app/types/settings.types";

/** Starters of a new function file (TypeScript; the handler types come from the tenant app). */
export const FUNCTION_TEMPLATES = [
  {
    id: "minimal",
    titleKey: "TEMPLATES.MINIMAL",
    descriptionKey: "TEMPLATES.MINIMAL_DESCRIPTION",
    code: `export default async function handler(input: FnInput, ctx: FnContext) {
  ctx.log.info("called", { method: input.method, path: input.path });
  return { ok: true, input: input.body };
}
`,
  },
  {
    id: "echo",
    titleKey: "TEMPLATES.ECHO",
    descriptionKey: "TEMPLATES.ECHO_DESCRIPTION",
    code: `export default async function handler(input: FnInput, ctx: FnContext) {
  return {
    method: input.method,
    path: input.path,
    query: input.query,
    body: input.body,
    caller: { userId: ctx.context.userId, roles: ctx.context.roles },
  };
}
`,
  },
  {
    id: "fetch",
    titleKey: "TEMPLATES.FETCH",
    descriptionKey: "TEMPLATES.FETCH_DESCRIPTION",
    code: `export default async function handler(input: FnInput, ctx: FnContext) {
  const response = await fetch("https://api.example.com/items?limit=10");
  if (!response.ok) {
    ctx.log.warn("upstream failed", { status: response.status });
    return { status: 502, body: { error: "Upstream failed" } };
  }
  const items: { id: string; name: string }[] = await response.json();
  return items.map((item) => ({ id: item.id, label: item.name }));
}
`,
  },
  {
    id: "database",
    titleKey: "TEMPLATES.DATABASE",
    descriptionKey: "TEMPLATES.DATABASE_DESCRIPTION",
    code: `// Code at the top of the file runs once, when the tenant app starts: the connection is reused by every call.
let client: any;

export default async function handler(input: FnInput, ctx: FnContext) {
  client ??= ctx.db;
  const items = await client.collection("items").find({}).limit(20).toArray();
  return { items };
}
`,
  },
] as const;

export type FunctionTemplateId = (typeof FUNCTION_TEMPLATES)[number]["id"];

export const middlewareTemplate = (name: string, phases: readonly MiddlewarePhase[]) => {
  const camel = name
    .split(/[-_]/)
    .filter(Boolean)
    .map((part, index) => (index === 0 ? part : part.charAt(0).toUpperCase() + part.slice(1)))
    .join("");
  const phaseList = phases.join(", ");
  return `// Runs in phase: ${phaseList}. Pick the functions it runs for in "Where it runs".
// Return a response to stop the call, or call next() to go on.
export default async function ${camel || "middleware"}(input: FnInput, ctx: FnContext, next: Next) {
  ctx.log.debug("${name}", { path: input.path });
  return next();
}
`;
};

export const LIB_TEMPLATE = `// Shared code. Import it in a function with: import { example } from "@lib/<name>";
export function example(value: string): string {
  return value.trim();
}
`;

export const INIT_TEMPLATE = `// Runs once when the tenant app starts, before the first call.
export default async function init(ctx: FnContext) {
  ctx.log.info("tenant app started");
}
`;

/**
 * The files every workspace starts with (server WorkspaceDefaults; blocks-functions DEFAULT_WORKSPACE_FILES). They
 * only log until someone changes them.
 */
export const DEFAULT_FILES: Readonly<Record<string, string>> = {
  "middleware/default.ts": `// Default middleware. It only logs. Change it or add your own.
export default async function middleware(input: FnInput, ctx: FnContext, next: Next) {
  console.log("middleware", input.method, input.path);
  return next();
}
`,
  "lib/index.ts": `// Shared code. Import it in a function with: import { log } from "@lib/index";
export function log(message: string): void {
  console.log(message);
}
`,
  "init.ts": `// Runs once when your functions start, before the first call. It only logs.
export default async function init(ctx: FnContext) {
  console.log("init");
}
`,
};
