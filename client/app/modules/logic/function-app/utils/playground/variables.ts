/** Playground variables (`{{name}}`): per user and project, kept in this browser only. */

export interface IPlaygroundVariable {
  id: string;
  name: string;
  value: string;
}

export const VARIABLE_NAME = /^[A-Za-z_][\w.-]{0,63}$/;
const REFERENCE = /\{\{\s*([A-Za-z_][\w.-]{0,63})\s*\}\}/g;
const MAX_VARIABLES = 100;

const storageKey = (tenantKey: string, userId: string | null) => `fn-playground-vars:${tenantKey}:${userId ?? "anonymous"}`;

/** Name → value. Rows with a bad name are skipped. */
export const variableValues = (variables: readonly IPlaygroundVariable[]): Map<string, string> =>
  new Map(variables.filter((item) => VARIABLE_NAME.test(item.name)).map((item) => [item.name, item.value]));

/** The text with each known `{{name}}` filled; unknown names stay as written so the caller sees them. */
export const substitute = (text: string, values: ReadonlyMap<string, string>) =>
  text.replaceAll(REFERENCE, (whole, name: string) => values.get(name) ?? whole);

/** The `{{names}}` used in the texts, each once. */
export const referencedVariables = (texts: readonly string[]): string[] => [...new Set(texts.flatMap((text) => [...text.matchAll(REFERENCE)].map((match) => match[1])))];

/** The `{{names}}` used in the text that have no value. */
export const missingVariables = (texts: readonly string[], values: ReadonlyMap<string, string>) => referencedVariables(texts).filter((name) => !values.has(name));

/** Why a name cannot be used, or null: not letters, digits, `_`, `-`, `.` (start with a letter or `_`), or taken by another row. */
export const variableNameError = (variable: IPlaygroundVariable, all: readonly IPlaygroundVariable[]): "invalid" | "duplicate" | null => {
  if (variable.name === "") return null;
  if (!VARIABLE_NAME.test(variable.name)) return "invalid";
  return all.some((item) => item.id !== variable.id && item.name === variable.name) ? "duplicate" : null;
};

const isVariable = (value: unknown): value is IPlaygroundVariable =>
  typeof value === "object" && value !== null && typeof (value as IPlaygroundVariable).name === "string" && typeof (value as IPlaygroundVariable).id === "string";

/** Old rows kept a starting and a current value: the value in use was the current one, else the starting one. */
const migrate = (item: IPlaygroundVariable & { initial?: unknown; current?: unknown }): IPlaygroundVariable => {
  const current = typeof item.current === "string" ? item.current : "";
  const initial = typeof item.initial === "string" ? item.initial : "";
  const value = typeof item.value === "string" ? item.value : current || initial;
  return { id: item.id, name: item.name, value };
};

/** The saved variables; a missing, blocked or broken storage gives an empty list. */
export const loadVariables = (tenantKey: string, userId: string | null): IPlaygroundVariable[] => {
  try {
    const parsed: unknown = JSON.parse(globalThis.localStorage.getItem(storageKey(tenantKey, userId)) ?? "[]");
    return Array.isArray(parsed)
      ? parsed.filter(isVariable).map(migrate)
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
