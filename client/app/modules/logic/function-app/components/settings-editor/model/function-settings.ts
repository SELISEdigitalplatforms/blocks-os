import {
  ROUTE_METHODS,
  type FunctionTrigger,
  type IFunctionSchedule,
  type IFunctionSettings,
  type RouteMethod,
} from "@/modules/logic/function-app/types/settings.types";
import { fnRules } from "@/modules/logic/function-app/hooks/fn-rules-store";
import type { IFnRules } from "@/modules/logic/function-app/types/fn-rules.types";

export const DEFAULT_CRON = "0 2 * * *";

export const triggersOf = (settings: IFunctionSettings): FunctionTrigger[] => settings.triggers ?? ["http"];

/** Turns one way to start the function on or off. Turning a schedule on adds a first one (daily 02:00 UTC). */
export const toggleTrigger = (settings: IFunctionSettings, trigger: FunctionTrigger, on: boolean): Partial<IFunctionSettings> => {
  const current = triggersOf(settings);
  const triggers = on ? [...new Set([...current, trigger])] : current.filter((item) => item !== trigger);
  const needsSchedule = on && trigger === "schedule" && !settings.schedules?.length;
  if (needsSchedule) return { triggers, schedules: [{ cron: DEFAULT_CRON }] };
  // Schedules need the schedule trigger: turning it off removes them too (the file never keeps schedules the build would ignore).
  return !on && trigger === "schedule" ? { triggers, schedules: [] } : { triggers };
};

/** Removes every saved schedule and turns the schedule trigger off. */
export const clearSchedules = (settings: IFunctionSettings): Partial<IFunctionSettings> => toggleTrigger(settings, "schedule", false);

export const routePathOf = (settings: IFunctionSettings) => settings.routes?.[0]?.path ?? "";

export const routeMethodsOf = (settings: IFunctionSettings): RouteMethod[] => [...new Set((settings.routes ?? []).map((route) => route.method))];

/**
 * The web address: one route per method, all on the same path. An empty path means "call it by its id" (no routes);
 * no method picked keeps POST.
 */
export const setWebRoute = (path: string, methods: readonly RouteMethod[]): Partial<IFunctionSettings> => {
  const clean = path.trim();
  if (!clean) return { routes: [] };
  const normalized = clean.startsWith("/") ? clean : `/${clean}`;
  const ordered = ROUTE_METHODS.filter((method) => methods.includes(method));
  const list: RouteMethod[] = ordered.length ? ordered : ["POST"];
  return { routes: list.map((method) => ({ method, path: normalized })) };
};

const isParam = (part: string) => part.startsWith(":");
const isOptional = (part: string) => isParam(part) && part.endsWith("?");
const paramName = (part: string) => part.slice(1).replace(/\?$/, "");

/** Characters, literal parts and the reserved first part (the build's `routes` patterns and reserved names). */
const routeTextProblem = (path: string, parts: string[], rules: IFnRules): string | null => {
  // The pattern is the Function BE's served rule (`GET /manage/rules`), not user input; it is built as served.
  // nosemgrep: javascript.lang.security.audit.detect-non-literal-regexp.detect-non-literal-regexp
  const literal = new RegExp(rules.routes.literalPattern);
  const badPart = parts.some((part) => !isParam(part) && part !== "*" && !literal.test(part));
  // The pattern is the Function BE's served rule (`GET /manage/rules`), not user input; it is built as served.
  // nosemgrep: javascript.lang.security.audit.detect-non-literal-regexp.detect-non-literal-regexp
  if (!new RegExp(rules.routes.pathPattern).test(path) || badPart) return "SETTINGS_TAB.ROUTE_BAD_CHARS";
  return rules.reservedNames.includes(parts[0] ?? "") ? "SETTINGS_TAB.ROUTE_RESERVED" : null;
};

/** Parameter names, the `*` place and names used twice. */
const routeParamProblem = (parts: string[], rules: IFnRules): string | null => {
  // The pattern is the Function BE's served rule (`GET /manage/rules`), not user input; it is built as served.
  // nosemgrep: javascript.lang.security.audit.detect-non-literal-regexp.detect-non-literal-regexp
  const nameRule = new RegExp(rules.routes.paramNamePattern);
  const names = parts.filter(isParam).map(paramName);
  if (names.some((name) => !nameRule.test(name))) return "SETTINGS_TAB.ROUTE_BAD_PARAM";
  const wildcardAt = parts.indexOf("*");
  if (wildcardAt >= 0 && wildcardAt !== parts.length - 1) return "SETTINGS_TAB.ROUTE_WILDCARD_LAST";
  return new Set(names).size === names.length ? null : "SETTINGS_TAB.ROUTE_PARAM_TWICE";
};

/** `:name?` (optional) may only end the address, never with `*` and never alone. */
const routeOptionalProblem = (parts: string[]): string | null => {
  const firstOptional = parts.findIndex(isOptional);
  if (firstOptional < 0) return null;
  if (parts.includes("*")) return "SETTINGS_TAB.ROUTE_OPTIONAL_WILDCARD";
  if (parts.slice(firstOptional).some((part) => !isOptional(part))) return "SETTINGS_TAB.ROUTE_OPTIONAL_END";
  return firstOptional === 0 ? "SETTINGS_TAB.ROUTE_OPTIONAL_ALONE" : null;
};

/**
 * Why a typed web address would be refused, as a `SETTINGS_TAB.ROUTE_*` text key; null when it is fine. The patterns
 * come from the service (`GET /manage/rules`); the order rules are code, checked against its `routePaths` cases.
 */
export const routeProblemOf = (path: string, rules: IFnRules = fnRules()): string | null => {
  const normalized = path.startsWith("/") ? path : `/${path}`;
  const parts = normalized.split("/").filter(Boolean);
  return routeTextProblem(normalized, parts, rules) ?? routeParamProblem(parts, rules) ?? routeOptionalProblem(parts);
};

/** "Use for this function" on a middleware: off = its name is in `skipMiddleware`. */
export const setMiddlewareUse = (settings: IFunctionSettings, name: string, use: boolean): Partial<IFunctionSettings> => {
  const others = (settings.skipMiddleware ?? []).filter((item) => item !== name);
  return { skipMiddleware: use ? others : [...others, name] };
};

export const addSchedule = (settings: IFunctionSettings, cron = DEFAULT_CRON): Partial<IFunctionSettings> => {
  const schedules = settings.schedules ?? [];
  return schedules.length >= fnRules().functionLimits.maxSchedules ? {} : { schedules: [...schedules, { cron }] };
};

export const updateSchedule = (settings: IFunctionSettings, index: number, next: IFunctionSchedule): Partial<IFunctionSettings> => ({
  schedules: (settings.schedules ?? []).map((item, at) => (at === index ? next : item)),
});

/** Removing the last schedule also turns the schedule trigger off (a schedule trigger with none would never run). */
export const removeSchedule = (settings: IFunctionSettings, index: number): Partial<IFunctionSettings> => {
  const schedules = (settings.schedules ?? []).filter((_, at) => at !== index);
  return schedules.length ? { schedules } : { schedules, triggers: triggersOf(settings).filter((item) => item !== "schedule") };
};
