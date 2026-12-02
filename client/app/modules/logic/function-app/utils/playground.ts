/** Local history of the Playground calls, and the Form view of a JSON body. Pure helpers; storage is per user. */

export const MAX_HISTORY = 20;

export interface IPlaygroundCall {
  id: number;
  functionId: string;
  method: string;
  /** Path after `/api/fn`, with the query. */
  path: string;
  body: string;
  /** Extra headers; the Authorization value is never kept. */
  headers: Record<string, string>;
  status: number;
  durationMs: number;
  at: number;
}

const storageKey = (tenantKey: string, userId: string | null) => `fn-playground-history:${tenantKey}:${userId ?? "anonymous"}`;

const isCall = (value: unknown): value is IPlaygroundCall =>
  typeof value === "object" && value !== null && typeof (value as IPlaygroundCall).id === "number" && typeof (value as IPlaygroundCall).path === "string";

/** The saved calls, newest first. Storage that is missing, blocked or broken gives an empty list. */
export const loadHistory = (tenantKey: string, userId: string | null): IPlaygroundCall[] => {
  try {
    const parsed: unknown = JSON.parse(globalThis.localStorage.getItem(storageKey(tenantKey, userId)) ?? "[]");
    return Array.isArray(parsed) ? parsed.filter(isCall).slice(0, MAX_HISTORY) : [];
  } catch {
    return [];
  }
};

/** Keeps the call list; a full or blocked storage is ignored (the list still works for this visit). */
export const saveHistory = (tenantKey: string, userId: string | null, calls: readonly IPlaygroundCall[]) => {
  try {
    globalThis.localStorage.setItem(storageKey(tenantKey, userId), JSON.stringify(calls.slice(0, MAX_HISTORY)));
  } catch {
    // Not saved; nothing else depends on it.
  }
};

/** The new call first; the same time never twice; at most MAX_HISTORY kept. */
export const addCall = (calls: readonly IPlaygroundCall[], call: IPlaygroundCall): IPlaygroundCall[] =>
  [call, ...calls.filter((item) => item.id !== call.id)].slice(0, MAX_HISTORY);

export interface IBodyField {
  id: number;
  name: string;
  value: string;
}

const isScalar = (value: unknown) => value === null || ["string", "number", "boolean"].includes(typeof value);

/** The fields of a flat JSON object body for the Form view; null when the body is not a flat object (use JSON). */
export const bodyToFields = (body: string): IBodyField[] | null => {
  if (!body.trim()) return [];
  try {
    const parsed: unknown = JSON.parse(body);
    if (typeof parsed !== "object" || parsed === null || Array.isArray(parsed)) return null;
    const entries = Object.entries(parsed);
    if (!entries.every(([, value]) => isScalar(value))) return null;
    return entries.map(([name, value], id) => ({ id, name, value: typeof value === "string" ? value : JSON.stringify(value) }));
  } catch {
    return null;
  }
};

/** A form value as JSON: numbers, true, false and null stay typed; anything else is text. */
const fieldValue = (text: string): unknown => {
  const trimmed = text.trim();
  if (trimmed === "") return text;
  try {
    const parsed: unknown = JSON.parse(trimmed);
    return isScalar(parsed) && typeof parsed !== "string" ? parsed : text;
  } catch {
    return text;
  }
};

/** The JSON body of the Form view; rows without a name are left out. */
export const fieldsToBody = (fields: readonly IBodyField[]): string =>
  JSON.stringify(Object.fromEntries(fields.filter((field) => field.name.trim()).map((field) => [field.name.trim(), fieldValue(field.value)])), null, 2);

/** `key: value` lines as headers; lines without a colon are ignored. */
export const parseHeaderLines = (text: string): Record<string, string> =>
  Object.fromEntries(
    text
      .split("\n")
      .map((line) => line.trim())
      .filter((line) => line.includes(":"))
      .map((line) => [line.slice(0, line.indexOf(":")).trim(), line.slice(line.indexOf(":") + 1).trim()] as const)
      .filter(([name]) => name.length > 0),
  );

/** Headers back as `key: value` lines (to show a saved call in the form). */
export const headerLines = (headers: Readonly<Record<string, string>>): string =>
  Object.entries(headers)
    .map(([name, value]) => `${name}: ${value}`)
    .join("\n");

/** The fields of a flat JSON answer as name / value rows for the Field / Value table; null for any other answer. */
export const answerRows = (body: string): [string, string][] | null => {
  const fields = bodyToFields(body);
  return fields && fields.length > 0 ? fields.map((field) => [field.name, field.value]) : null;
};

export interface IPlaygroundDraft {
  method: string;
  path: string;
  query: string;
  body: string;
  /** `key: value` lines. */
  headers: string;
  authorization: string;
}

export const EMPTY_DRAFT: IPlaygroundDraft = { method: "POST", path: "/", query: "", body: "{\n  \n}", headers: "", authorization: "" };

/** GET and HEAD calls have no body. */
export const hasBody = (method: string) => method !== "GET" && method !== "HEAD";

/** The path after `/api/fn`, with the query and a leading slash. */
export const callPath = (draft: Pick<IPlaygroundDraft, "path" | "query">) => {
  const query = draft.query.trim().replace(/^\?/, "");
  const path = draft.path.startsWith("/") ? draft.path : `/${draft.path}`;
  return query ? `${path}?${query}` : path;
};

/** The headers of a call: the typed lines, plus Authorization when one is given. */
export const callHeaders = (draft: Pick<IPlaygroundDraft, "headers" | "authorization">): Record<string, string> => ({
  ...parseHeaderLines(draft.headers),
  ...(draft.authorization.trim() ? { Authorization: draft.authorization.trim() } : {}),
});

/** A saved call back as a form: its Authorization is never saved, so that field comes back empty. */
export const draftOfCall = (call: IPlaygroundCall): IPlaygroundDraft => {
  const [path, query = ""] = call.path.split("?");
  return { method: call.method, path, query, body: call.body, headers: headerLines(call.headers), authorization: "" };
};

/** The call without its Authorization header (a token must not stay in the browser). */
export const withoutAuthorization = (headers: Readonly<Record<string, string>>) =>
  Object.fromEntries(Object.entries(headers).filter(([name]) => name.toLowerCase() !== "authorization"));

/** `curl` and `fetch` versions of a call, for Copy as curl / Copy as fetch. */
export const callSnippets = (address: string, tenantKey: string, method: string, headers: Readonly<Record<string, string>>, body: string | undefined) => {
  const curl = [
    `curl -X ${method} "${address}"`,
    `  -H "x-blocks-key: ${tenantKey}"`,
    ...Object.entries(headers).map(([name, value]) => `  -H "${name}: ${value}"`),
    ...(body === undefined ? [] : ['  -H "Content-Type: application/json"', `  -d '${body.replaceAll("\n", " ")}'`]),
  ].join(" \\\n");
  const options = { method, headers: { "x-blocks-key": tenantKey, ...headers, ...(body === undefined ? {} : { "Content-Type": "application/json" }) }, ...(body === undefined ? {} : { body }) };
  return { curl, fetchCode: `await fetch("${address}", ${JSON.stringify(options, null, 2)});` };
};
