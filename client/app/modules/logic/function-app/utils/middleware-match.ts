import type { IFunctionEntry, IMiddlewareEntry, MiddlewarePhase } from "@/modules/logic/function-app/types/settings.types";

/**
 * The tenant app's middleware matching (the one small copy of blocks-functions `matchesFunction`): a middleware runs
 * for a function when its `functions` and `tags` rules both match and the function does not skip it. Checks on the
 * caller, path or method live in the middleware code. The service's `middlewareMatch` cases (`GET /manage/rules`) are
 * run against this code when the rules load (`ruleMismatches`); a difference shows in the status bar.
 */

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

/** The match rules alone (the function's own "skip" list not counted). */
export const matchesFunction = (entry: IMiddlewareEntry, fn: IFunctionEntry) => functionsMatch(entry, fn) && tagsMatch(entry, fn);

/** Runs for the function: the rules match and the function does not skip it. */
export const runsFor = (entry: IMiddlewareEntry, fn: IFunctionEntry) => !fn.skipMiddleware.includes(entry.name) && matchesFunction(entry, fn);

/** Middleware in run order: by `order`, then name (the wrapper's sort). */
export const sortMiddleware = <T extends IMiddlewareEntry>(all: readonly T[]): T[] =>
  [...all].sort((a, b) => a.order - b.order || a.name.localeCompare(b.name));

/** The middleware of one phase, in run order. */
export const phaseList = <T extends IMiddlewareEntry>(all: readonly T[], phase: MiddlewarePhase): T[] =>
  sortMiddleware(all.filter((entry) => entry.phases.includes(phase)));

/** The functions a middleware runs for. */
export const matchedFunctions = (entry: IMiddlewareEntry, functions: readonly IFunctionEntry[]) => functions.filter((fn) => runsFor(entry, fn));

/** How many functions a middleware runs for. */
export const appliesTo = (entry: IMiddlewareEntry, functions: readonly IFunctionEntry[]) => matchedFunctions(entry, functions).length;
