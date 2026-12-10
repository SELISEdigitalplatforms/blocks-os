/** The Playground request model: one open tab = one draft. Pure helpers, no storage. */

export type RequestKind = "http" | "action" | "schedule" | "websocket";
export type BodyMode = "none" | "json" | "form" | "urlencoded" | "text";
/** `cookie`: signed in as the viewer by the browser cookie (same host only); `none`: key only; `bearer`: a pasted token. */
export type AuthMode = "cookie" | "none" | "bearer";
export type TestKind = "status" | "exists" | "equals" | "time";

export const BODY_MODES: readonly BodyMode[] = ["none", "json", "form", "urlencoded", "text"];
export const AUTH_MODES: readonly AuthMode[] = ["cookie", "none", "bearer"];

/**
 * True when the Playground runs on the host that serves `/api/fn` (no public host set = the console's own host), so the
 * browser's sign-in cookie reaches the function. Cookies are never sent to another domain.
 */
export const isSameFunctionHost = (publicHost: string, origin: string = globalThis.location?.origin ?? ""): boolean => {
  if (!publicHost) return true;
  try {
    return new URL(publicHost).host === new URL(origin).host;
  } catch {
    return false;
  }
};

/** "Signed in as me" when the cookie can work, else "Key only". */
export const defaultAuthMode = (sameHost: boolean): AuthMode => (sameHost ? "cookie" : "none");
export const HTTP_METHODS = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD"] as const;

/** Kept only because saved requests store it: the Playground sets no call time limit (0), and a stored value is ignored. */
export const DEFAULT_TIMEOUT_MS = 0;

export interface IKeyValue {
  id: string;
  name: string;
  value: string;
  enabled: boolean;
  /** Form data only: a file picked for this field (never saved). */
  file?: File | null;
}

export interface IRequestTest {
  id: string;
  kind: TestKind;
  /** `body.id` for exists / equals. */
  path: string;
  /** Status code, expected value, or the time limit in ms. */
  value: string;
}

export interface IRequestSettings {
  timeoutMs: number;
  followRedirects: boolean;
}

export interface IRequestDraft {
  /** Tab id (local). */
  id: string;
  name: string;
  kind: RequestKind;
  functionId: string | null;
  method: string;
  /** Address after `/api/fn`, without the query; may hold `:params` and `{{variables}}`. */
  path: string;
  /** Values of the `:params` in the path, by name. */
  pathValues: Record<string, string>;
  params: IKeyValue[];
  headers: IKeyValue[];
  bodyMode: BodyMode;
  body: string;
  formFields: IKeyValue[];
  authMode: AuthMode;
  /** Bearer token for this tab only; never saved, never put in history. */
  token: string;
  actionName: string | null;
  scheduleIndex: number | null;
  tests: IRequestTest[];
  settings: IRequestSettings;
  /** The saved request this tab came from (to update it in place). */
  savedId: string | null;
  savedVersion: number | null;
  folderId: string | null;
}

let counter = 0;
/** A local id for rows and tabs (not shown, not stored on the server). */
export const localId = (prefix = "r") => {
  counter += 1;
  return `${prefix}${Date.now().toString(36)}${counter.toString(36)}`;
};

export const emptyRow = (): IKeyValue => ({ id: localId("kv"), name: "", value: "", enabled: true });

export const newDraft = (patch: Partial<IRequestDraft> = {}): IRequestDraft => ({
  id: localId("tab"),
  name: "",
  kind: "http",
  functionId: null,
  method: "GET",
  path: "/",
  pathValues: {},
  params: [],
  headers: [],
  bodyMode: "none",
  body: "",
  formFields: [],
  authMode: "cookie",
  token: "",
  actionName: null,
  scheduleIndex: null,
  tests: [],
  settings: { timeoutMs: DEFAULT_TIMEOUT_MS, followRedirects: true },
  savedId: null,
  savedVersion: null,
  folderId: null,
  ...patch,
});

/** GET and HEAD calls carry no body. */
export const hasBody = (method: string) => method !== "GET" && method !== "HEAD";

/** A call that can change data: every method but GET/HEAD, and every Action or schedule run. */
export const changesData = (draft: Pick<IRequestDraft, "kind" | "method">) =>
  draft.kind === "action" || draft.kind === "schedule" || (draft.kind === "http" && hasBody(draft.method));

const PARAM = /:([A-Za-z_]\w*)/g;

/** The `:name` params of a path, in order, each once (`/orders/:id` → `["id"]`). */
export const routeParams = (path: string): string[] => {
  const names = [...path.split("?")[0].matchAll(PARAM)].map((match) => match[1]);
  return [...new Set(names)];
};

/** The path with each `:name` replaced by its value (URL-encoded); a param without value stays as written. */
export const fillPath = (path: string, values: Readonly<Record<string, string>>) =>
  path.replaceAll(PARAM, (whole, name: string) => (values[name] ? encodeURIComponent(values[name]) : whole));

/** The enabled rows that have a name. */
export const activeRows = (rows: readonly IKeyValue[]) => rows.filter((row) => row.enabled && row.name.trim() !== "");

/** `name: value` lines (one per row) for Bulk edit. Turned-off rows start with `//`. */
export const rowsToText = (rows: readonly IKeyValue[], separator = ":") =>
  rows
    .filter((row) => row.name.trim() !== "")
    .map((row) => `${row.enabled ? "" : "//"}${row.name}${separator} ${row.value}`)
    .join("\n");

/** Bulk edit text back to rows; lines without the separator are ignored, `//` turns a row off. */
export const textToRows = (text: string, separator = ":"): IKeyValue[] =>
  text
    .split("\n")
    .map((line) => line.trim())
    .filter((line) => line.includes(separator))
    .map((line) => {
      const enabled = !line.startsWith("//");
      const body = enabled ? line : line.slice(2).trim();
      const at = body.indexOf(separator);
      return { id: localId("kv"), name: body.slice(0, at).trim(), value: body.slice(at + 1).trim(), enabled };
    })
    .filter((row) => row.name !== "");

/** Rows from a query string (`a=1&b=2`), used when an address with `?` is typed or pasted. */
export const queryToRows = (query: string): IKeyValue[] =>
  [...new URLSearchParams(query.replace(/^\?/, "")).entries()].map(([name, value]) => ({ id: localId("kv"), name, value, enabled: true }));

/** Splits a typed address into the path and its query rows. */
export const splitAddress = (address: string): { path: string; params: IKeyValue[] | null } => {
  const at = address.indexOf("?");
  if (at < 0) return { path: address, params: null };
  return { path: address.slice(0, at), params: queryToRows(address.slice(at + 1)) };
};

/** The query string of the enabled params (`?a=1&b=2`, or empty). */
export const queryOf = (rows: readonly IKeyValue[]) => {
  const search = new URLSearchParams();
  activeRows(rows).forEach((row) => search.append(row.name.trim(), row.value));
  const text = search.toString();
  return text ? `?${text}` : "";
};

/** What the address bar shows: path plus the enabled query params (variables not filled). */
export const addressOf = (draft: Pick<IRequestDraft, "path" | "params">) => {
  const path = draft.path.startsWith("/") ? draft.path : `/${draft.path}`;
  const query = activeRows(draft.params)
    .map((row) => `${row.name.trim()}=${row.value}`)
    .join("&");
  return query ? `${path}?${query}` : path;
};

const isAuthorization = (name: string) => ["authorization", "proxy-authorization", "cookie"].includes(name.trim().toLowerCase());
const isBearerValue = (value: string) => value.trim().toLowerCase().startsWith("bearer ");

/** Rows without sign-in data: no Authorization / Cookie header and no `Bearer …` value anywhere. */
export const withoutSecrets = (rows: readonly IKeyValue[]): IKeyValue[] =>
  rows.filter((row) => !isAuthorization(row.name) && !isBearerValue(row.value)).map((row) => ({ id: row.id, name: row.name, value: row.value, enabled: row.enabled }));

/** The draft as it may be stored (history, saved requests): token gone, sign-in headers gone, files gone. */
export const storableDraft = (draft: IRequestDraft): IRequestDraft => ({
  ...draft,
  token: "",
  headers: withoutSecrets(draft.headers),
  params: withoutSecrets(draft.params),
  formFields: withoutSecrets(draft.formFields),
});

/** Short label of a request for tabs and lists. */
export const labelOf = (draft: Pick<IRequestDraft, "name" | "kind" | "functionId" | "path" | "actionName">) => {
  if (draft.name.trim()) return draft.name.trim();
  if (draft.kind === "action") return draft.actionName ?? draft.functionId ?? "";
  if (draft.kind === "schedule") return draft.functionId ?? "";
  return draft.path || "/";
};

/** The badge text of a request: the method, or ACTION / SCHED / WS. */
export const badgeOf = (draft: Pick<IRequestDraft, "kind" | "method">) => {
  if (draft.kind === "action") return "ACTION";
  if (draft.kind === "schedule") return "SCHED";
  if (draft.kind === "websocket") return "WS";
  return draft.method;
};
