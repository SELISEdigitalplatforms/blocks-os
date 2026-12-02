import type {
  FunctionTrigger,
  IFunctionEntry,
  IMiddlewareEntry,
  MiddlewarePhase,
  MiddlewareTrigger,
} from "@/modules/logic/function-app/types/settings.types";

/**
 * The tenant app's middleware matching (blocks-functions `wrapper/src/shared/middleware-match.ts`), for the preview
 * and the chain lists. The static part (functions, tags, triggers, access, environments, skip list, phases) is exact.
 * Routes, methods and roles are known only per request: here they read "matches some calls".
 */

/** Run kinds of a function: an `action` function also runs queue items. */
export const runKindsOf = (fn: IFunctionEntry): MiddlewareTrigger[] =>
  fn.triggers.flatMap((trigger: FunctionTrigger): MiddlewareTrigger[] => (trigger === "action" ? ["action", "queue"] : [trigger]));

/** Phases of a middleware that can run for a run kind (`after` only runs for http). */
export const phasesFor = (entry: IMiddlewareEntry, kind: MiddlewareTrigger): MiddlewarePhase[] =>
  entry.phases.filter((phase) => phase !== "after" || kind === "http");

const listed = (names: readonly string[] | undefined, fn: IFunctionEntry) => (names ?? []).some((name) => name === fn.id || name === fn.name);

const functionsMatch = (entry: IMiddlewareEntry, fn: IFunctionEntry) => {
  const rule = entry.match?.functions;
  if (!rule) return true;
  if (listed(rule.exclude, fn)) return false; // Exclude beats include.
  return rule.include === undefined || listed(rule.include, fn);
};

const tagsMatch = (entry: IMiddlewareEntry, fn: IFunctionEntry) => {
  const rule = entry.match?.tags;
  if (!rule) return true;
  const tags = new Set(fn.tags);
  return (
    (rule.any === undefined || rule.any.some((tag) => tags.has(tag))) &&
    (rule.all === undefined || rule.all.every((tag) => tags.has(tag))) &&
    !rule.none?.some((tag) => tags.has(tag))
  );
};

/** The part of `match` known at start, for one run kind. `environment` undefined = ignore environments. */
export const staticMatch = (entry: IMiddlewareEntry, fn: IFunctionEntry, kind: MiddlewareTrigger, environment?: string): boolean => {
  const match = entry.match ?? {};
  return (
    phasesFor(entry, kind).length > 0 &&
    !fn.skipMiddleware.includes(entry.name) &&
    functionsMatch(entry, fn) &&
    tagsMatch(entry, fn) &&
    (match.triggers === undefined || match.triggers.includes(kind)) &&
    (match.access === undefined || match.access.includes(fn.visibility)) &&
    (environment === undefined || match.environments === undefined || match.environments.includes(environment))
  );
};

/** True when the middleware also needs request facts (routes, methods or roles). */
export const hasRequestMatch = (entry: IMiddlewareEntry) => {
  const match = entry.match ?? {};
  return match.routes !== undefined || match.methods !== undefined || match.roles !== undefined;
};

/** Why a middleware does not run for a function, as a reason code, or null when it does for at least one run kind. */
export type NoMatchReason = "skipped" | "excluded" | "notIncluded" | "tags" | "triggers" | "access" | "environment" | "phases";

export const noMatchReason = (entry: IMiddlewareEntry, fn: IFunctionEntry, environment?: string): NoMatchReason | null => {
  const kinds = runKindsOf(fn);
  if (kinds.some((kind) => staticMatch(entry, fn, kind, environment))) return null;
  const match = entry.match ?? {};
  if (fn.skipMiddleware.includes(entry.name)) return "skipped";
  if (listed(match.functions?.exclude, fn)) return "excluded";
  if (!functionsMatch(entry, fn)) return "notIncluded";
  if (!tagsMatch(entry, fn)) return "tags";
  if (match.access && !match.access.includes(fn.visibility)) return "access";
  if (environment && match.environments && !match.environments.includes(environment)) return "environment";
  if (match.triggers && !kinds.some((kind) => match.triggers?.includes(kind))) return "triggers";
  return "phases";
};

/** Middleware in run order: by `order`, then name (the wrapper's sort). */
export const sortMiddleware = <T extends IMiddlewareEntry>(all: readonly T[]): T[] =>
  [...all].sort((a, b) => a.order - b.order || a.name.localeCompare(b.name));

export interface IChainItem {
  entry: IMiddlewareEntry;
  phase: MiddlewarePhase;
  /** Runs only for some calls (route, method or role rules). */
  conditional: boolean;
}

/**
 * The chain of one function for its main run kind: `before` middleware in order, then the function, then `after`
 * and `error` middleware. `ignoreSkips` lists skipped middleware too (the function's settings page shows them with
 * their switch).
 */
export const chainFor = (
  fn: IFunctionEntry,
  all: readonly IMiddlewareEntry[],
  options: { environment?: string; ignoreSkips?: boolean } = {},
): { before: IChainItem[]; after: IChainItem[] } => {
  const subject = options.ignoreSkips ? { ...fn, skipMiddleware: [] } : fn;
  const kinds = runKindsOf(subject);
  const kind = kinds[0] ?? "http";
  const sorted = sortMiddleware(all).filter((entry) => staticMatch(entry, subject, kind, options.environment));
  const item = (entry: IMiddlewareEntry, phase: MiddlewarePhase): IChainItem => ({ entry, phase, conditional: hasRequestMatch(entry) });
  return {
    before: sorted.filter((entry) => phasesFor(entry, kind).includes("before")).map((entry) => item(entry, "before")),
    after: [
      ...sorted.filter((entry) => phasesFor(entry, kind).includes("after")).map((entry) => item(entry, "after")),
      ...sorted.filter((entry) => entry.phases.includes("error")).map((entry) => item(entry, "error")),
    ],
  };
};

/** How many functions a middleware runs for (at least for some calls). */
export const appliesTo = (entry: IMiddlewareEntry, functions: readonly IFunctionEntry[], environment?: string) =>
  functions.filter((fn) => noMatchReason(entry, fn, environment) === null).length;
