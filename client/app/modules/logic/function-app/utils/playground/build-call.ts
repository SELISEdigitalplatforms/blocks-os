import { activeRows, fillPath, hasBody, queryOf, type IKeyValue, type IRequestDraft } from "@/modules/logic/function-app/utils/playground/model";
import { normalizeToken } from "@/modules/logic/function-app/utils/playground/token";
import { referencedVariables, substitute } from "@/modules/logic/function-app/utils/playground/variables";

/** One HTTP call, ready to send: variables filled, params in the path, the body in its wire form. */
export interface ICallSpec {
  method: string;
  /** Path after `/api/fn`, with the query. */
  path: string;
  /** Headers the user set, plus Content-Type and Authorization (from Auth) when they apply. */
  headers: Record<string, string>;
  /** What fetch sends. */
  body?: string | FormData | URLSearchParams;
  /** The body as text, for code snippets (form data shows `name=value` lines). */
  bodyText?: string;
  followRedirects: boolean;
}

const CONTENT_TYPE: Record<string, string | undefined> = {
  json: "application/json",
  urlencoded: "application/x-www-form-urlencoded",
  text: "text/plain",
};

const fillRows = (rows: readonly IKeyValue[], values: ReadonlyMap<string, string>): IKeyValue[] =>
  activeRows(rows).map((row) => ({ ...row, name: substitute(row.name.trim(), values), value: substitute(row.value, values) }));

const hasHeader = (headers: Record<string, string>, name: string) => Object.keys(headers).some((key) => key.toLowerCase() === name);

const bodyOf = (draft: IRequestDraft, values: ReadonlyMap<string, string>): Pick<ICallSpec, "body" | "bodyText"> => {
  if (!hasBody(draft.method) || draft.bodyMode === "none") return {};
  if (draft.bodyMode === "form") {
    const form = new FormData();
    const rows = fillRows(draft.formFields, values);
    rows.forEach((row) => form.append(row.name, row.file ?? row.value));
    const shown = (row: IKeyValue) => (row.file ? "@" + row.file.name : row.value);
    return { body: form, bodyText: rows.map((row) => `${row.name}=${shown(row)}`).join("\n") };
  }
  if (draft.bodyMode === "urlencoded") {
    const search = new URLSearchParams();
    fillRows(draft.formFields, values).forEach((row) => search.append(row.name, row.value));
    return { body: search, bodyText: search.toString() };
  }
  const text = substitute(draft.body, values);
  return { body: text, bodyText: text };
};

/** The call of an HTTP draft. A Bearer token (Auth) is added as Authorization; it is never stored. */
export const buildCall = (draft: IRequestDraft, values: ReadonlyMap<string, string>): ICallSpec => {
  const pathValues = Object.fromEntries(Object.entries(draft.pathValues).map(([name, value]) => [name, substitute(value, values)]));
  const rawPath = substitute(fillPath(draft.path, pathValues), values);
  const path = rawPath.startsWith("/") ? rawPath : `/${rawPath}`;
  const headers: Record<string, string> = Object.fromEntries(fillRows(draft.headers, values).map((row) => [row.name, row.value]));
  const { body, bodyText } = bodyOf(draft, values);
  const type = CONTENT_TYPE[draft.bodyMode];
  if (body !== undefined && type && !hasHeader(headers, "content-type")) headers["Content-Type"] = type;
  const token = normalizeToken(substitute(draft.token, values));
  if (draft.authMode === "bearer" && token) headers.Authorization = `Bearer ${token}`;
  return {
    method: draft.method,
    path: `${path}${queryOf(fillRows(draft.params, values))}`,
    headers,
    body,
    bodyText,
    followRedirects: draft.settings.followRedirects,
  };
};

/** Every text of the draft that may hold `{{variables}}` (to list the ones without value). */
export const draftTexts = (draft: IRequestDraft) => [
  draft.path,
  draft.body,
  draft.token,
  ...draft.params.flatMap((row) => [row.name, row.value]),
  ...draft.headers.flatMap((row) => [row.name, row.value]),
  ...draft.formFields.flatMap((row) => [row.name, row.value]),
];

export type VariableArea = "address" | "params" | "headers" | "body" | "token";

const rowTexts = (rows: IRequestDraft["params"]) => rows.flatMap((row) => [row.name, row.value]);

/** Where each `{{name}}` is used by the draft: name → areas, in a fixed order. */
export const variableUsage = (draft: IRequestDraft): Map<string, VariableArea[]> => {
  const areas: [VariableArea, string[]][] = [
    ["address", [draft.path, ...Object.values(draft.pathValues)]],
    ["params", rowTexts(draft.params)],
    ["headers", rowTexts(draft.headers)],
    ["body", [draft.body, ...rowTexts(draft.formFields)]],
    ["token", draft.authMode === "bearer" ? [draft.token] : []],
  ];
  const usage = new Map<string, VariableArea[]>();
  for (const [area, texts] of areas) {
    for (const name of referencedVariables(texts)) usage.set(name, [...(usage.get(name) ?? []), area]);
  }
  return usage;
};
