/**
 * Pure helpers of the Data tab's record edit drawer: what to select, the form values of a loaded record, which fields
 * changed, the PATCH body, field checks and how a failed request is shown.
 *
 * Number and JSON values are handled as text taken from the response with `transformJsonLossless`, so a large
 * integer such as 9007199254740993 is shown, compared and sent exactly as written.
 */
import type { ShapeField } from "@/modules/data/data-gateway/rest/entity-shape";
import { transformJsonLossless } from "@/modules/data/data-gateway/rest/lossless-json";
import type { RecordFailure } from "@/modules/data/data-gateway/rest/record-api";
import { sampleValue } from "@/modules/data/data-gateway/rest/sample-values";

export type FieldKind = "string" | "int" | "float" | "boolean" | "datetime" | "enum" | "json";

/** Text for text-like inputs; a boolean for a switch; undefined when a switch or select holds no value yet. */
export type FormValue = string | boolean | undefined;

export type FormValues = Record<string, FormValue>;

export type TranslateParams = Readonly<Record<string, string | number>>;

export type Translate = (key: string, params?: TranslateParams) => string;

/** A field check that failed: an i18n key of `data.gateway.schema` and its parameters. */
export type FieldIssue = { key: string; params?: TranslateParams };

const INT_PATTERN = /^-?\d+$/;
const FLOAT_PATTERN = /^-?(?:0|[1-9]\d*)(?:\.\d+)?(?:[eE][+-]?\d+)?$/;
/** What a `datetime-local` input with `step="1"` holds: seconds are left out when they are zero. */
const LOCAL_DATE_TIME = /^(\d{4}-\d{2}-\d{2}T\d{2}:\d{2})(:\d{2})?(?:\.\d+)?$/;

/** The input a published field gets; arrays, DTO objects and GeoJson are edited as JSON. */
export function fieldKind(field: ShapeField): FieldKind {
  if (field.isArray) return "json";
  switch (field.type) {
    case "String":
      return "string";
    case "Int":
      return "int";
    case "Float":
      return "float";
    case "Boolean":
      return "boolean";
    case "DateTime":
      return "datetime";
    case "Enum":
      return "enum";
    default:
      return "json";
  }
}

/** `select` names: the published item type's top-level fields minus the PII set. */
export function buildSelect(selectable: string[], pii: ReadonlySet<string>): string[] {
  return selectable.filter((name) => !pii.has(name));
}

/** The record without any PII key, before it reaches React state. */
export function stripPii(
  record: Record<string, unknown>,
  pii: ReadonlySet<string>,
): Record<string, unknown> {
  return Object.fromEntries(Object.entries(record).filter(([key]) => !pii.has(key)));
}

/** A field's value from the response text with its number tokens as written; null when absent or null. */
function losslessFieldText(bodyText: string, name: string, space?: number): string | null {
  const result = transformJsonLossless(
    bodyText,
    (value) =>
      typeof value === "object" && value !== null
        ? ((value as Record<string, unknown>)[name] ?? null)
        : null,
    space,
  );
  return result.ok && result.text !== "null" ? result.text : null;
}

/** An ISO date-time as the `datetime-local` text of the same instant in UTC, "YYYY-MM-DDTHH:mm:ss". */
export function toUtcInputValue(value: unknown): string {
  if (typeof value !== "string" || value === "") return "";
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? "" : date.toISOString().slice(0, 19);
}

/** The `datetime-local` text, read as UTC, as the gateway's "YYYY-MM-DDTHH:mm:ssZ"; null when it is not a date. */
export function toWireDateTime(text: string): string | null {
  const match = LOCAL_DATE_TIME.exec(text.trim());
  if (!match) return null;
  const wire = `${match[1]}${match[2] ?? ":00"}Z`;
  return Number.isNaN(Date.parse(wire)) ? null : wire;
}

/** The initial form value of one non-PII field. */
function initialValue(field: ShapeField, raw: unknown, bodyText: string): FormValue {
  const isEmpty = raw === null || raw === undefined;
  switch (fieldKind(field)) {
    case "string":
      return isEmpty ? "" : String(raw);
    case "int":
    case "float":
      return isEmpty ? "" : (losslessFieldText(bodyText, field.name) ?? "");
    case "boolean":
      return typeof raw === "boolean" ? raw : undefined;
    case "enum":
      return typeof raw === "string" ? raw : undefined;
    case "datetime":
      return toUtcInputValue(raw);
    default:
      return isEmpty ? "" : (losslessFieldText(bodyText, field.name, 2) ?? "");
  }
}

/** Initial form values of a loaded record. PII fields and null or absent fields start empty. */
export function toFormValues(
  record: Record<string, unknown>,
  bodyText: string,
  editable: ShapeField[],
  pii: ReadonlySet<string>,
): FormValues {
  const values: FormValues = {};
  for (const field of editable) {
    values[field.name] = pii.has(field.name)
      ? ""
      : initialValue(field, record[field.name], bodyText);
  }
  return values;
}

/** Sorted keys, so two JSON texts compare by structure; numbers stay as written. */
function canonicalJson(text: string): string | null {
  const sortKeys = (value: unknown): unknown => {
    if (Array.isArray(value)) return value.map(sortKeys);
    if (typeof value === "object" && value !== null) {
      return Object.fromEntries(
        Object.keys(value)
          .sort((a, b) => a.localeCompare(b))
          .map((key) => [key, sortKeys((value as Record<string, unknown>)[key])]),
      );
    }
    return value;
  };
  const result = transformJsonLossless(text, sortKeys);
  return result.ok ? result.text : null;
}

function isChanged(
  field: ShapeField,
  initial: FormValue,
  current: FormValue,
  isPii: boolean,
): boolean {
  if (isPii) return typeof current === "string" && current !== "";
  const kind = fieldKind(field);
  if (kind === "int" || kind === "float") return String(current ?? "").trim() !== initial;
  if (kind === "datetime") {
    const now = String(current ?? "");
    if (now === "" || initial === "") return now !== initial;
    const wire = toWireDateTime(now);
    return wire === null || Date.parse(wire) !== Date.parse(`${String(initial)}Z`);
  }
  if (kind === "json") {
    const now = String(current ?? "").trim();
    if (now === "" || initial === "") return now !== initial;
    const canonical = canonicalJson(now);
    return canonical === null || canonical !== canonicalJson(String(initial));
  }
  return current !== initial;
}

/** Names of the fields whose value differs from the loaded record, in published order. */
export function diffChangedFields(
  editable: ShapeField[],
  initial: FormValues,
  current: FormValues,
  pii: ReadonlySet<string>,
): string[] {
  return editable
    .filter((field) =>
      isChanged(field, initial[field.name], current[field.name], pii.has(field.name)),
    )
    .map((field) => field.name);
}

type ShapeIssue = { kind: "unknown-key" | "expected-object" | "expected-array"; path: string };

/** Whether a non-array value of this field must be a JSON object: a DTO (with known children) or GeoJson. */
const expectsObject = (field: Pick<ShapeField, "type" | "children">): boolean =>
  field.children !== undefined || field.type === "GeoJson";

const isJsonObject = (value: unknown): value is Record<string, unknown> =>
  typeof value === "object" && value !== null && !Array.isArray(value);

/**
 * The first place where `value` doesn't fit the published field shape: a key outside the DTO `children`, an object
 * where an array is published, or the reverse. Paths are relative to the field (`""` is the field itself). A null
 * item or a scalar's own type is left to the gateway, which names the field in its answer.
 */
function findShapeIssue(
  value: unknown,
  field: Pick<ShapeField, "type" | "isArray" | "children">,
  path: string,
): ShapeIssue | null {
  if (field.isArray) {
    if (!Array.isArray(value)) return { kind: "expected-array", path };
    for (const [index, item] of value.entries()) {
      if (item === null) continue;
      const found = findShapeIssue(item, { ...field, isArray: false }, `${path}[${index}]`);
      if (found) return found;
    }
    return null;
  }
  if (!expectsObject(field)) return null;
  if (!isJsonObject(value)) return { kind: "expected-object", path };
  if (!field.children) return null;
  const children = new Map(field.children.map((child) => [child.name, child]));
  for (const [key, item] of Object.entries(value)) {
    const child = children.get(key);
    const at = path ? `${path}.${key}` : key;
    if (!child) return { kind: "unknown-key", path: at };
    if (item === null) continue;
    const found = findShapeIssue(item, child, at);
    if (found) return found;
  }
  return null;
}

function shapeIssueToFieldIssue({ kind, path }: ShapeIssue): FieldIssue {
  if (kind === "unknown-key")
    return { key: "RECORD_FIELD_INPUT.UNKNOWN_KEY", params: { key: path } };
  const expected = kind === "expected-object" ? "OBJECT" : "ARRAY";
  return path
    ? { key: `RECORD_FIELD_INPUT.NESTED_EXPECTED_${expected}`, params: { path } }
    : { key: `RECORD_FIELD_INPUT.EXPECTED_${expected}` };
}

/** A JSON example of the published field shape, shown under its editor (sample values from the REST playground). */
export function jsonExample(field: ShapeField): string {
  return JSON.stringify(sampleValue(field));
}

/** Checks a JSON editor's text: valid JSON, not the `null` literal, and the published shape (objects, arrays, DTO keys). */
export function checkJsonField(text: string, field: ShapeField): FieldIssue | null {
  const result = transformJsonLossless(text, (value) => value);
  if (!result.ok) return { key: "RECORD_FIELD_INPUT.INVALID_JSON" };
  const value: unknown = JSON.parse(text);
  if (value === null) return { key: "RECORD_FIELD_INPUT.NULL_NOT_ALLOWED" };
  const issue = findShapeIssue(value, field, "");
  return issue ? shapeIssueToFieldIssue(issue) : null;
}

const issue = (key: string): FieldIssue => ({ key });

/** The check of a non-empty typed value by its kind; null when it is valid. */
function checkText(field: ShapeField, kind: FieldKind, text: string): FieldIssue | null {
  switch (kind) {
    case "int":
      return INT_PATTERN.test(text) ? null : issue("RECORD_FIELD_INPUT.INVALID_WHOLE_NUMBER");
    case "float":
      return FLOAT_PATTERN.test(text) ? null : issue("RECORD_FIELD_INPUT.INVALID_NUMBER");
    case "datetime":
      return toWireDateTime(text) === null ? issue("RECORD_FIELD_INPUT.INVALID_DATE_TIME") : null;
    case "json":
      return checkJsonField(text, field);
    case "boolean":
      return text === "true" || text === "false" ? null : issue("RECORD_FIELD_INPUT.INVALID_VALUE");
    case "enum":
      return field.enumValues?.includes(text) ? null : issue("RECORD_FIELD_INPUT.INVALID_VALUE");
    default:
      return null;
  }
}

/** True when emptying this field would clear a value the record has, which the gateway can't do (no null). */
function clearsValue(kind: FieldKind, initial: FormValue, isPii: boolean): boolean {
  if (isPii || kind === "string") return false;
  return initial !== "" && initial !== undefined;
}

/** The check of one field's current value; null when it can be sent (or is left unchanged). */
export function checkField(
  field: ShapeField,
  initial: FormValue,
  current: FormValue,
  isPii: boolean,
): FieldIssue | null {
  const kind = fieldKind(field);
  // A switch or select can only hold valid values; PII inputs are typed as text.
  if (!isPii && (kind === "boolean" || kind === "enum")) return null;
  const text = typeof current === "string" ? current.trim() : "";
  if (text === "")
    return clearsValue(kind, initial, isPii) ? issue("RECORD_FIELD_INPUT.CANT_BE_CLEARED") : null;
  return checkText(field, kind, text);
}

/** A changed field's value as JSON text; numbers and JSON go in as typed, so nothing is rounded. */
function encodeValue(field: ShapeField, value: FormValue): string {
  if (typeof value === "boolean") return String(value);
  const text = typeof value === "string" ? value : "";
  switch (fieldKind(field)) {
    case "string":
      return JSON.stringify(text);
    case "datetime":
      return JSON.stringify(toWireDateTime(text) ?? text.trim());
    case "enum":
      return JSON.stringify(text.trim());
    default:
      // int, float, json, and a boolean typed into a PII input: the trimmed text as written.
      return text.trim();
  }
}

/** The PATCH body, assembled as text: only `changed` names that are editable, with their encoded values. */
export function buildPatchBody(
  editable: ShapeField[],
  changed: string[],
  values: FormValues,
): string {
  const parts = editable
    .filter((field) => changed.includes(field.name))
    .map((field) => `${JSON.stringify(field.name)}:${encodeValue(field, values[field.name])}`);
  return `{${parts.join(",")}}`;
}

/** Splits the gateway's field errors into the ones a form field shows (by top segment) and the rest. */
export function mapProblemToFields(
  errors: { field?: string; message: string }[],
  fieldNames: string[],
): { byField: Record<string, string>; unmapped: string[] } {
  const byField: Record<string, string> = {};
  const unmapped: string[] = [];
  for (const error of errors) {
    const top = (error.field ?? "").split(/[.[]/)[0];
    const name =
      fieldNames.find((candidate) => candidate === top) ??
      (top
        ? fieldNames.find((candidate) => candidate.toLowerCase() === top.toLowerCase())
        : undefined);
    if (name) {
      byField[name] = byField[name] ? `${byField[name]} ${error.message}` : error.message;
    } else {
      unmapped.push(error.message);
    }
  }
  return { byField, unmapped };
}

/** What the drawer or dialog does with a failed request (spec §6.5). */
export type FailureOutcome = {
  /** Messages under form fields, by field name. */
  fieldErrors: Record<string, string>;
  /** Lines of one error toast; empty for none. */
  toast: string[];
  /** Close the drawer or dialog. */
  close: boolean;
  /** Refetch the list's current page once. */
  refetch: boolean;
};

const STATUSES_WITH_DETAIL: ReadonlySet<number> = new Set([400, 401, 403, 404, 409, 413, 415, 500]);

/** The text of a failed answer: the problem's detail (or title) for the statuses the gateway documents. */
function statusMessage(
  failure: Extract<RecordFailure, { kind: "status" }>,
  t: Translate,
): string[] {
  const generic = t("RECORD_ACTIONS.GATEWAY_ANSWERED", { status: failure.status });
  const { problem } = failure;
  if (!problem || !STATUSES_WITH_DETAIL.has(failure.status)) return [generic];
  const lines = [problem.detail || problem.title || generic];
  if (failure.status === 500 && failure.traceId) {
    lines.push(t("RECORD_ACTIONS.TRACE_ID", { traceId: failure.traceId }));
  }
  return lines;
}

const NOTHING: FailureOutcome = { fieldErrors: {}, toast: [], close: false, refetch: false };

/** A failed `PATCH` or `DELETE`; `fieldNames` are the drawer's fields (none for the delete dialog). */
export function describeWriteFailure(
  failure: RecordFailure,
  fieldNames: string[],
  t: Translate,
): FailureOutcome {
  switch (failure.kind) {
    case "aborted":
      return NOTHING;
    case "path-refused":
      return { ...NOTHING, toast: [t("RECORD_ACTIONS.ID_CANT_BE_USED")] };
    case "no-response":
      return { ...NOTHING, toast: [t("RECORD_ACTIONS.REQUEST_DIDN_T_COMPLETE")], refetch: true };
  }
  if (failure.status === 404) {
    return { ...NOTHING, toast: statusMessage(failure, t), close: true, refetch: true };
  }
  const errors = failure.problem?.errors ?? [];
  if ((failure.status === 400 || failure.status === 409) && errors.length > 0) {
    const { byField, unmapped } = mapProblemToFields(errors, fieldNames);
    const detail = failure.problem?.detail;
    return { ...NOTHING, fieldErrors: byField, toast: detail ? [...unmapped, detail] : unmapped };
  }
  return { ...NOTHING, toast: statusMessage(failure, t) };
}

/** A failed `GET`: 404 closes and refetches with a toast; other failures are shown inline with Retry. */
export function describeLoadFailure(
  failure: RecordFailure,
  t: Translate,
):
  | { kind: "none" }
  | { kind: "gone"; toast: string[] }
  | { kind: "refused"; toast: string[] }
  | { kind: "inline"; message: string } {
  switch (failure.kind) {
    case "aborted":
      return { kind: "none" };
    case "path-refused":
      return { kind: "refused", toast: [t("RECORD_ACTIONS.ID_CANT_BE_USED")] };
    case "no-response":
      return { kind: "inline", message: t("RECORD_EDIT_DRAWER.LOAD_DIDN_T_COMPLETE") };
  }
  if (failure.status === 404) return { kind: "gone", toast: statusMessage(failure, t) };
  return { kind: "inline", message: statusMessage(failure, t).join(" ") };
}
