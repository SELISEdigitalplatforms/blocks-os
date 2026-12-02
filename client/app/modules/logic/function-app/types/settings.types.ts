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

export const MIDDLEWARE_TRIGGERS = ["http", "action", "schedule", "queue", "websocket"] as const;
export type MiddlewareTrigger = (typeof MIDDLEWARE_TRIGGERS)[number];

export type FunctionAccess = "public" | "private";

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
  routes?: IFunctionRoute[];
  triggers?: FunctionTrigger[];
  bodyLimitBytes?: number;
  rateLimitPerMinute?: number;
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

export interface IRoleRule {
  any?: string[];
  all?: string[];
}

/** Where a middleware runs. Every given field must match (AND); a missing field matches anything. */
export interface IMiddlewareMatch {
  functions?: INameRule;
  tags?: ITagRule;
  routes?: string[];
  methods?: RouteMethod[];
  triggers?: MiddlewareTrigger[];
  access?: FunctionAccess[];
  environments?: string[];
  roles?: IRoleRule;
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
