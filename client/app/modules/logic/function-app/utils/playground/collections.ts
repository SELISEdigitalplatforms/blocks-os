import { tStatic } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import type { Snapshot } from "@/modules/logic/function-app/hooks/use-workspace-snapshot";
import type { IFunctionSchedule } from "@/modules/logic/function-app/types/settings.types";
import { parseFunctionSettings, toFunctionEntry } from "@/modules/logic/function-app/utils/settings-files";
import { functionIdOf, functionSettingsFile } from "@/modules/logic/function-app/utils/workspace";
import { hasBody, newDraft, type IRequestDraft } from "@/modules/logic/function-app/utils/playground/model";

/** One thing the Playground can start for a deployed function: a route, an Action, a schedule or a WebSocket. */
export interface ICollectionEntry {
  key: string;
  kind: IRequestDraft["kind"];
  /** Method, action name, cron, or WS path: what the row shows. */
  label: string;
  method: string;
  path: string;
  actionName: string | null;
  scheduleIndex: number | null;
}

export interface IDeployedFunction {
  id: string;
  name: string;
  /** From the function's settings; no settings file = private. */
  visibility: "public" | "signed-in" | "private";
  entries: ICollectionEntry[];
  /** The input check (JSON Schema) of the function, if its settings have one. */
  schema: unknown;
}

const strings = (value: unknown): string[] => (Array.isArray(value) ? value.filter((item): item is string => typeof item === "string") : []);

/** A route from a settings file may miss its path or method (the file is user-edited): path falls back to "/", method to GET. */
const routePath = (route: { path?: unknown } | null | undefined) => (typeof route?.path === "string" && route.path !== "" ? route.path : "/");
const routeMethod = (route: { method?: unknown } | null | undefined) => (typeof route?.method === "string" && route.method.trim() !== "" ? route.method.trim() : "GET");

const httpEntries = (id: string, routes: { method: string; path: string }[]): ICollectionEntry[] => {
  if (routes.length === 0) return [{ key: `${id}:http`, kind: "http", label: "POST", method: "POST", path: `/${id}`, actionName: null, scheduleIndex: null }];
  return routes.map((route, index) => {
    const method = routeMethod(route);
    return { key: `${id}:http:${index}`, kind: "http", label: method, method, path: routePath(route), actionName: null, scheduleIndex: null };
  });
};

const entriesOf = (id: string, content: string | undefined): Omit<IDeployedFunction, "id"> => {
  const settings = parseFunctionSettings(content);
  const fn = toFunctionEntry(id, settings);
  const entries: ICollectionEntry[] = [];
  if (fn.triggers.includes("http")) entries.push(...httpEntries(id, fn.routes));
  if (fn.triggers.includes("action")) {
    strings(settings.actions).forEach((action) =>
      entries.push({ key: `${id}:action:${action}`, kind: "action", label: action, method: "POST", path: "", actionName: action, scheduleIndex: null }),
    );
  }
  if (fn.triggers.includes("schedule")) {
    const schedules: IFunctionSchedule[] = Array.isArray(settings.schedules) ? settings.schedules : [];
    schedules.forEach((schedule, index) =>
      entries.push({ key: `${id}:schedule:${index}`, kind: "schedule", label: String(schedule.cron ?? ""), method: "POST", path: "", actionName: null, scheduleIndex: index }),
    );
  }
  if (fn.triggers.includes("websocket")) {
    const path = typeof fn.routes[0]?.path === "string" && fn.routes[0].path !== "" ? fn.routes[0].path : `/${id}`;
    entries.push({ key: `${id}:ws`, kind: "websocket", label: path, method: "GET", path, actionName: null, scheduleIndex: null });
  }
  return { name: fn.name, visibility: fn.visibility, entries, schema: settings.schema };
};

/** The functions of the live version, sorted, each with what can be started (from its settings file). */
export const deployedFunctions = (snapshot: Snapshot | null): IDeployedFunction[] => {
  if (!snapshot) return [];
  const ids = [...new Set([...snapshot.keys()].map(functionIdOf).filter((id): id is string => id !== null))].sort((a, b) => a.localeCompare(b));
  return ids.map((id) => ({ id, ...entriesOf(id, snapshot.get(functionSettingsFile(id))) }));
};

/**
 * A new tab for one entry of a function. Auth starts as the function needs it: Key only for a public function, a
 * Bearer token for a private one.
 */
export const draftOfEntry = (fn: IDeployedFunction, entry: ICollectionEntry): IRequestDraft => {
  const withBody = entry.kind === "action" || (entry.kind === "http" && hasBody(entry.method));
  return newDraft({
    authMode: fn.visibility === "public" ? "none" : "bearer",
    kind: entry.kind,
    functionId: fn.id,
    method: entry.method,
    path: entry.path,
    actionName: entry.actionName,
    scheduleIndex: entry.scheduleIndex,
    bodyMode: withBody ? "json" : "none",
    body: withBody ? samplePayload(fn) : "",
  });
};

type JsonSchema = { type?: unknown; properties?: Record<string, JsonSchema>; items?: JsonSchema; required?: unknown; minItems?: unknown; enum?: unknown };

const schemaOf = (value: unknown): JsonSchema | null => (value && typeof value === "object" && !Array.isArray(value) ? (value as JsonSchema) : null);

const typeText = (schema: JsonSchema) => {
  const type = Array.isArray(schema.type) ? schema.type.join(" | ") : String(schema.type ?? "any");
  return typeof schema.minItems === "number" ? tStatic(FUNCTION_APP_MODULE, "PG.SCHEMA_AT_LEAST", { type, min: schema.minItems }) : type;
};

/** "Expected input": `name: type` lines from the function's JSON Schema, nested by two spaces; empty without schema. */
export const schemaLines = (value: unknown, depth = 0): string[] => {
  const schema = schemaOf(value);
  if (!schema || depth > 4) return [];
  const item = schemaOf(schema.items);
  const properties = schema.properties ?? (item?.properties ? item.properties : undefined);
  if (!properties) return [];
  return Object.entries(properties).flatMap(([name, child]) => {
    const childSchema = schemaOf(child) ?? {};
    return [`${"  ".repeat(depth)}${name}: ${typeText(childSchema)}`, ...schemaLines(childSchema, depth + 1)];
  });
};

const SAMPLE: Record<string, unknown> = { string: "", number: 0, integer: 0, boolean: false, null: null };

/** A sample value for a schema: every property with an empty value of its type. */
export const sampleOf = (value: unknown, depth = 0): unknown => {
  const schema = schemaOf(value);
  if (!schema || depth > 4) return null;
  if (Array.isArray(schema.enum) && schema.enum.length > 0) return schema.enum[0];
  if (schema.properties) return Object.fromEntries(Object.entries(schema.properties).map(([name, child]) => [name, sampleOf(child, depth + 1)]));
  if (schema.type === "array") return schema.items ? [sampleOf(schema.items, depth + 1)] : [];
  if (schema.type === "object") return {};
  return SAMPLE[String(schema.type)] ?? null;
};

/** The sample body text of a function: from its schema, else `{}`. */
export const samplePayload = (fn: Pick<IDeployedFunction, "schema">) => (fn.schema ? JSON.stringify(sampleOf(fn.schema), null, 2) : "{\n  \n}");
