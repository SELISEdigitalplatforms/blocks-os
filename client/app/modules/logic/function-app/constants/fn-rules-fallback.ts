import type { IFnRules, ISdkTypes } from "@/modules/logic/function-app/types/fn-rules.types";

/**
 * Used ONLY while the Function BE cannot be reached (`GET /api/fn/manage/rules`); the console then shows a quiet
 * notice. The service's answer always wins, so these values are a safe guess, not a copy to keep in step: the build
 * checks everything again. No example cases: there is nothing to compare with offline.
 */
const BLOCKED_NAMES = [
  "http",
  "https",
  "http2",
  "net",
  "tls",
  "dgram",
  "dns",
  "dns/promises",
  "child_process",
  "worker_threads",
  "cluster",
  "vm",
  "inspector",
  "inspector/promises",
  "v8",
  "module",
  "repl",
  "wasi",
  "trace_events",
];
const BLOCKED_MESSAGE = "Functions may not use this Node module.";

export const FALLBACK_RULES: IFnRules = {
  version: "built-in",
  functionId: { pattern: "^[a-z0-9][a-z0-9-]{0,62}$", message: "lowercase letters, digits and -, max 63" },
  label: { pattern: String.raw`^[A-Za-z0-9][\w.:-]{0,63}$`, message: "letters, digits, _ . : -; max 64" },
  reservedNames: ["manage"],
  routes: {
    pathPattern: String.raw`^\/[A-Za-z0-9._~:*?/-]{0,255}$`,
    paramNamePattern: String.raw`^[A-Za-z_]\w{0,63}$`,
    literalPattern: "^[A-Za-z0-9._~-]+$",
    maxRoutes: 50,
    methods: ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD"],
  },
  triggers: ["http", "action", "schedule", "websocket"],
  functionLimits: {
    maxFunctions: 500,
    maxNameLength: 128,
    maxBodyLimitBytes: 10 * 1024 * 1024,
    maxRateLimitPerMinute: 1_000_000,
    maxSchedules: 5,
    maxCronLength: 128,
    maxSchedulePayloadBytes: 64 * 1024,
  },
  workspace: {
    maxFiles: 2000,
    maxFileBytes: 2 * 1024 * 1024,
    maxTotalBytes: 10 * 1024 * 1024,
    maxPathLength: 200,
    maxSegmentLength: 100,
    maxSubFolders: 3,
    maxLockfileBytes: 5 * 1024 * 1024,
  },
  middleware: { maxMiddleware: 100, maxChain: 20, maxTags: 20, maxListItems: 500 },
  earlyScan: { maxFiles: 50, maxCodeBytes: 2 * 1024 * 1024, maxPackages: 50 },
  actions: {
    namePattern: String.raw`^(?!fn\.)[a-z][a-z0-9]*(?:\.[a-z][a-z0-9-]*){0,4}$`,
    fieldNamePattern: String.raw`^[A-Za-z_]\w{0,63}$`,
    fieldTypes: ["string", "number", "boolean", "string[]", "number[]", "object", "object[]"],
    maxActions: 200,
    maxNameLength: 100,
    maxLabelLength: 120,
    maxFields: 50,
  },
  blockedModules: BLOCKED_NAMES.flatMap((name) => [
    { name, message: BLOCKED_MESSAGE },
    { name: `node:${name}`, message: BLOCKED_MESSAGE },
  ]),
  cases: { middlewareMatch: [], routePaths: [] },
};

/**
 * Loose author types while the real SDK types cannot be loaded: the global names exist (no false errors), but
 * `ctx.` has no completion. `FnWorkflowActions` / `FnFunctionTargets` stay interfaces so the generated action types
 * still merge into them.
 */
export const FALLBACK_SDK_TYPES: ISdkTypes = {
  version: "built-in",
  files: {
    "functions.d.ts": [
      "export interface FnWorkflowActions {}",
      "export interface FnFunctionTargets {}",
      "export type FnContext = any;",
      "export type FnHandler<I = unknown, O = unknown> = (input: I, ctx: FnContext) => O | Promise<O>;",
      "export type FnMiddleware<I = unknown> = { before?: (input: I, ctx: FnContext, next: (input?: unknown) => void) => unknown; after?: (result: unknown, input: I, ctx: FnContext) => unknown; error?: (error: unknown, input: I, ctx: FnContext) => unknown };",
      "export type InitHooks = { onStart?(ctx: any): void | Promise<void>; onStop?(ctx: any): void | Promise<void> };",
      "",
    ].join("\n"),
    "globals.d.ts": [
      "import type * as Sdk from './functions.js';",
      "declare global {",
      "  type FnContext = Sdk.FnContext;",
      "  type FnHandler<I = unknown, O = unknown> = Sdk.FnHandler<I, O>;",
      "  type FnMiddleware<I = unknown> = Sdk.FnMiddleware<I>;",
      "  type InitHooks = Sdk.InitHooks;",
      "}",
      "export {};",
      "",
    ].join("\n"),
  },
};
