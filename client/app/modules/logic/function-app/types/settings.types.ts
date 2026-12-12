/**
 * The settings files of the workspace, in the shape of the blocks-functions build contract
 * (`packages/contracts/src/build.ts`). The builder's schema is strict, so only these fields are written.
 * `actions` is OS-only (the Action names routed to the inbox); OS removes it before the build.
 */

export const ROUTE_METHODS = ["GET", "POST", "PUT", "PATCH", "DELETE"] as const;
export type RouteMethod = (typeof ROUTE_METHODS)[number] | "HEAD";

export const FUNCTION_TRIGGERS = ["http", "action", "schedule", "websocket"] as const;
export type FunctionTrigger = (typeof FUNCTION_TRIGGERS)[number];

export const MIDDLEWARE_PHASES = ["before", "after", "error"] as const;
export type MiddlewarePhase = (typeof MIDDLEWARE_PHASES)[number];

export type FunctionAccess = "public" | "signed-in" | "private";

export type AccessMatch = "any" | "all";
export type AccessCombine = "or" | "and";

/**
 * Extra rules for signed-in callers (visibility private only): the roles (slugs) and permissions (resource keys) the
 * caller's token must carry. `roleMatch`/`permissionMatch`: any or all of each list; `combine`: how the two lists join
 * when both are set. Left out when both lists are empty.
 */
export interface IFunctionAccessRules {
  /**
   * The Blocks protected-endpoint check: the function's IAM permission (`fn::<id>::<8 random>`; old ones `fn::<id>::call`).
   * Cannot be combined with the other fields (those are old rules the migration moves). The OS console creates it in IAM
   * through IAM's own API when the function becomes Private; it never changes and stays in IAM when the function goes.
   */
  resource?: string;
  roles?: string[];
  permissions?: string[];
  roleMatch?: AccessMatch;
  permissionMatch?: AccessMatch;
  combine?: AccessCombine;
}

export interface IFunctionRoute {
  method: RouteMethod;
  path: string;
}

export interface IFunctionSchedule {
  cron: string;
  payload?: unknown;
}

/** `.blocks/functions/<id>.json`. `id`, `name` and `file` are filled by OS from the path. */
export interface IFunctionSettings {
  name?: string;
  visibility?: FunctionAccess;
  access?: IFunctionAccessRules;
  routes?: IFunctionRoute[];
  triggers?: FunctionTrigger[];
  bodyLimitBytes?: number;
  rateLimitPerMinute?: number;
  /** Public functions only: "anonymous" = a bad token makes the call anonymous instead of 401/403. */
  invalidToken?: "refuse" | "anonymous";
  /** Give the code a root admin's impersonation token too (ctx.token, ctx.blocks); default false. */
  allowImpersonatedToken?: boolean;
  schedules?: IFunctionSchedule[];
  schema?: unknown;
  tags?: string[];
  skipMiddleware?: string[];
  actions?: string[];
}

export interface INameRule {
  include?: string[];
  exclude?: string[];
}

export interface ITagRule {
  any?: string[];
  all?: string[];
  none?: string[];
}

/**
 * Where a middleware runs: both given parts must match (AND); a missing part matches any function. Checks on the
 * caller, path or method are written in the middleware code, not here.
 */
export interface IMiddlewareMatch {
  functions?: INameRule;
  tags?: ITagRule;
}

/** `.blocks/middleware/<name>.json`. `name` and `file` are filled by OS from the path. */
export interface IMiddlewareSettings {
  order: number;
  phases: MiddlewarePhase[];
  match?: IMiddlewareMatch;
}

/** A function as the list and the middleware preview see it: its id plus its settings with defaults. */
export interface IFunctionEntry {
  id: string;
  name: string;
  visibility: FunctionAccess;
  triggers: FunctionTrigger[];
  routes: IFunctionRoute[];
  tags: string[];
  skipMiddleware: string[];
}

export interface IMiddlewareEntry {
  name: string;
  order: number;
  phases: MiddlewarePhase[];
  match?: IMiddlewareMatch;
}
