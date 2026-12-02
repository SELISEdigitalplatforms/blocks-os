/** Playground variables (`{{name}}`): per user and project, kept in this browser only. */

export interface IPlaygroundVariable {
  id: string;
  name: string;
  /** The value a new list starts with. */
  initial: string;
  /** The value used now; empty = use the starting value. */
  current: string;
}

export const VARIABLE_NAME = /^[A-Za-z_][\w.-]{0,63}$/;
const REFERENCE = /\{\{\s*([A-Za-z_][\w.-]{0,63})\s*\}\}/g;
const MAX_VARIABLES = 100;

const storageKey = (tenantKey: string, userId: string | null) => `fn-playground-vars:${tenantKey}:${userId ?? "anonymous"}`;

/** Name → value in use (current, else starting value). Rows with a bad name are skipped. */
export const variableValues = (variables: readonly IPlaygroundVariable[]): Map<string, string> =>
  new Map(variables.filter((item) => VARIABLE_NAME.test(item.name)).map((item) => [item.name, item.current || item.initial]));

/** The text with each known `{{name}}` filled; unknown names stay as written so the caller sees them. */
export const substitute = (text: string, values: ReadonlyMap<string, string>) =>
  text.replaceAll(REFERENCE, (whole, name: string) => values.get(name) ?? whole);

/** The `{{names}}` used in the text that have no value. */
export const missingVariables = (texts: readonly string[], values: ReadonlyMap<string, string>) => {
  const names = texts.flatMap((text) => [...text.matchAll(REFERENCE)].map((match) => match[1]));
  return [...new Set(names)].filter((name) => !values.has(name));
};

const isVariable = (value: unknown): value is IPlaygroundVariable =>
  typeof value === "object" && value !== null && typeof (value as IPlaygroundVariable).name === "string" && typeof (value as IPlaygroundVariable).id === "string";

/** The saved variables; a missing, blocked or broken storage gives an empty list. */
export const loadVariables = (tenantKey: string, userId: string | null): IPlaygroundVariable[] => {
  try {
    const parsed: unknown = JSON.parse(globalThis.localStorage.getItem(storageKey(tenantKey, userId)) ?? "[]");
    return Array.isArray(parsed)
      ? parsed.filter(isVariable).map((item) => ({ ...item, initial: String(item.initial ?? ""), current: String(item.current ?? "") }))
      : [];
  } catch {
    return [];
  }
};

/** Keeps the list; a full or blocked storage is ignored (the list still works for this visit). */
export const saveVariables = (tenantKey: string, userId: string | null, variables: readonly IPlaygroundVariable[]) => {
  try {
    globalThis.localStorage.setItem(storageKey(tenantKey, userId), JSON.stringify(variables.slice(0, MAX_VARIABLES)));
  } catch {
    // Not saved; the values stay for this visit.
  }
};
