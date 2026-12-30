import {
  FUNCTION_TRIGGERS,
  MIDDLEWARE_PHASES,
  type FunctionTrigger,
  type IFunctionEntry,
  type IFunctionSettings,
  type IMiddlewareEntry,
  type IMiddlewareMatch,
  type IMiddlewareSettings,
  type MiddlewarePhase,
} from "@/modules/logic/function-app/types/settings.types";

/** Middleware defaults OS fills in the build entry when the file leaves them out. */
export const DEFAULT_MIDDLEWARE_ORDER = 100;

const parseObject = (content: string | null | undefined): Record<string, unknown> => {
  if (!content?.trim()) return {};
  try {
    const value: unknown = JSON.parse(content);
    return value && typeof value === "object" && !Array.isArray(value) ? (value as Record<string, unknown>) : {};
  } catch {
    return {};
  }
};

const strings = (value: unknown): string[] | undefined =>
  Array.isArray(value) ? value.filter((item): item is string => typeof item === "string") : undefined;

/** A function settings file, read leniently: a broken file reads as no settings (the save check reports it). */
export const parseFunctionSettings = (content: string | null | undefined): IFunctionSettings => {
  const raw = parseObject(content);
  return raw as IFunctionSettings;
};

/** The function as the build sees it: defaults private and `http`, like OS's WorkspaceSettings.FunctionEntry. */
export const toFunctionEntry = (id: string, settings: IFunctionSettings): IFunctionEntry => ({
  id,
  name: typeof settings.name === "string" && settings.name ? settings.name : id,
  visibility: settings.visibility === "public" || settings.visibility === "signed-in" ? settings.visibility : "private",
  triggers: (strings(settings.triggers) ?? ["http"]).filter((t): t is FunctionTrigger =>
    (FUNCTION_TRIGGERS as readonly string[]).includes(t),
  ),
  routes: Array.isArray(settings.routes) ? settings.routes : [],
  tags: strings(settings.tags) ?? [],
  skipMiddleware: strings(settings.skipMiddleware) ?? [],
});

const objectOf = (value: unknown): Record<string, unknown> | undefined =>
  value && typeof value === "object" && !Array.isArray(value) ? (value as Record<string, unknown>) : undefined;

/** Only the name lists the builder takes; anything else (old rule keys, unknown parts) is dropped. */
const pickLists = <K extends string>(value: unknown, keys: readonly K[]): Partial<Record<K, string[]>> | undefined => {
  const source = objectOf(value);
  if (!source) return undefined;
  const result: Partial<Record<K, string[]>> = {};
  keys.forEach((key) => {
    const list = strings(source[key]);
    if (list) result[key] = list;
  });
  return result;
};

/**
 * The match of a middleware: `functions { include, exclude }` and `tags { any, all, none }` only. Old rule keys
 * (routes, methods, triggers, access, environments, roles) are dropped, so a save never writes them back.
 */
export const cleanMatch = (value: unknown): IMiddlewareMatch | undefined => {
  const functions = pickLists(objectOf(value)?.functions, ["include", "exclude"] as const);
  const tags = pickLists(objectOf(value)?.tags, ["any", "all", "none"] as const);
  if (!objectOf(value)) return undefined;
  return { ...(functions ? { functions } : {}), ...(tags ? { tags } : {}) };
};

export const parseMiddlewareSettings = (content: string | null | undefined): IMiddlewareSettings => {
  const raw = parseObject(content);
  const phases = (strings(raw.phases) ?? ["before"]).filter((p): p is MiddlewarePhase =>
    (MIDDLEWARE_PHASES as readonly string[]).includes(p),
  );
  const match = cleanMatch(raw.match);
  return {
    order: typeof raw.order === "number" && Number.isInteger(raw.order) ? raw.order : DEFAULT_MIDDLEWARE_ORDER,
    phases: phases.length > 0 ? phases : ["before"],
    ...(match ? { match } : {}),
  };
};

export const toMiddlewareEntry = (name: string, settings: IMiddlewareSettings): IMiddlewareEntry => ({ name, ...settings });

const isEmptyValue = (value: unknown): boolean => {
  if (value === undefined || value === null) return true;
  if (Array.isArray(value)) return value.length === 0;
  if (typeof value === "object") return Object.values(value as Record<string, unknown>).every(isEmptyValue);
  return false;
};

/**
 * Drops empty lists and empty rule objects, so "leave a rule empty to allow any" writes no field at all — an empty
 * `include: []` would match nothing in the builder.
 */
export const pruneEmpty = <T extends Record<string, unknown>>(value: T): Partial<T> => {
  const result: Record<string, unknown> = {};
  Object.entries(value).forEach(([key, item]) => {
    if (isEmptyValue(item)) return;
    if (item && typeof item === "object" && !Array.isArray(item)) {
      const inner = pruneEmpty(item as Record<string, unknown>);
      if (Object.keys(inner).length > 0) result[key] = inner;
      return;
    }
    result[key] = item;
  });
  return result as Partial<T>;
};

/** Writes a settings object as the file text: 2-space JSON with a trailing newline, empty fields removed. */
export const serializeSettings = (settings: IFunctionSettings | IMiddlewareSettings): string =>
  `${JSON.stringify(pruneEmpty(settings as unknown as Record<string, unknown>), null, 2)}\n`;

/** Changes one field of a function settings file and returns the new text (other fields are kept as they are). */
export const patchFunctionSettings = (content: string | null | undefined, patch: Partial<IFunctionSettings>): string =>
  serializeSettings({ ...parseFunctionSettings(content), ...patch });
