import type { IWorkspaceChangeOp } from "@/modules/logic/function-app/types/functions-editor.types";
import {
  ROUTE_METHODS,
  type FunctionTrigger,
  type IFunctionSchedule,
  type IFunctionSettings,
  type RouteMethod,
} from "@/modules/logic/function-app/types/settings.types";

/** The builder takes at most 5 schedules per function. */
export const MAX_SCHEDULES = 5;
export const DEFAULT_CRON = "0 2 * * *";

export const triggersOf = (settings: IFunctionSettings): FunctionTrigger[] => settings.triggers ?? ["http"];

/** Turns one way to start the function on or off. Turning a schedule on adds a first one (daily 02:00 UTC). */
export const toggleTrigger = (settings: IFunctionSettings, trigger: FunctionTrigger, on: boolean): Partial<IFunctionSettings> => {
  const current = triggersOf(settings);
  const triggers = on ? [...new Set([...current, trigger])] : current.filter((item) => item !== trigger);
  const needsSchedule = on && trigger === "schedule" && !settings.schedules?.length;
  return needsSchedule ? { triggers, schedules: [{ cron: DEFAULT_CRON }] } : { triggers };
};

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

const PARAM_NAME = /^[A-Za-z_]\w{0,63}$/;

/**
 * Why a typed web address would be refused (same rules as the builder, parameter part only), as a
 * `SETTINGS_TAB.ROUTE_*` text key; null when it is fine. `:name?` (optional) may only end the address.
 */
export const routeProblemOf = (path: string): string | null => {
  const parts = path.split("/").filter(Boolean);
  const firstOptional = parts.findIndex((part) => part.startsWith(":") && part.endsWith("?"));
  const badName = parts.some((part) => part.startsWith(":") && !PARAM_NAME.test(part.slice(1).replace(/\?$/, "")));
  const wildcardAt = parts.indexOf("*");
  if (badName) return "SETTINGS_TAB.ROUTE_BAD_PARAM";
  if (wildcardAt >= 0 && wildcardAt !== parts.length - 1) return "SETTINGS_TAB.ROUTE_WILDCARD_LAST";
  if (firstOptional < 0) return null;
  if (wildcardAt >= 0) return "SETTINGS_TAB.ROUTE_OPTIONAL_WILDCARD";
  if (parts.slice(firstOptional).some((part) => !(part.startsWith(":") && part.endsWith("?")))) return "SETTINGS_TAB.ROUTE_OPTIONAL_END";
  return firstOptional === 0 ? "SETTINGS_TAB.ROUTE_OPTIONAL_ALONE" : null;
};

/** "Use for this function" on a middleware: off = its name is in `skipMiddleware`. */
export const setMiddlewareUse = (settings: IFunctionSettings, name: string, use: boolean): Partial<IFunctionSettings> => {
  const others = (settings.skipMiddleware ?? []).filter((item) => item !== name);
  return { skipMiddleware: use ? others : [...others, name] };
};

export const addSchedule = (settings: IFunctionSettings, cron = DEFAULT_CRON): Partial<IFunctionSettings> => {
  const schedules = settings.schedules ?? [];
  return schedules.length >= MAX_SCHEDULES ? {} : { schedules: [...schedules, { cron }] };
};

export const updateSchedule = (settings: IFunctionSettings, index: number, next: IFunctionSchedule): Partial<IFunctionSettings> => ({
  schedules: (settings.schedules ?? []).map((item, at) => (at === index ? next : item)),
});

/** Removing the last schedule also turns the schedule trigger off (a schedule trigger with none would never run). */
export const removeSchedule = (settings: IFunctionSettings, index: number): Partial<IFunctionSettings> => {
  const schedules = (settings.schedules ?? []).filter((_, at) => at !== index);
  return schedules.length ? { schedules } : { schedules, triggers: triggersOf(settings).filter((item) => item !== "schedule") };
};

/** Deleting a function: its code and its settings file go in one batch, so neither is left alone. */
export const deleteFunctionOps = (codePath: string, settingsPath: string, existing: ReadonlySet<string>): IWorkspaceChangeOp[] =>
  [codePath, settingsPath].filter((path) => existing.has(path)).map((path) => ({ op: "delete", path }));
