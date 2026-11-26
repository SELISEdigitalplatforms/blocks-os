import { tStatic } from "@seliseblocks/genesis-os/i18n";

const DATA_GATEWAY_SCHEMA_MODULE = "data.gateway.schema";
const t = (key: string, options?: Readonly<Record<string, string | number>>) =>
  tStatic(DATA_GATEWAY_SCHEMA_MODULE, `IMPORT_SCHEMA_MODAL.${key}`, options);

/** The `Message` codes of the preview and apply endpoints that the dialog handles itself. */
export type SchemaImportErrorCode =
  | "FILE_NOT_FOUND"
  | "FILE_TOO_LARGE"
  | "INVALID_FILE"
  | "CONTENT_HASH_MISMATCH"
  | "FILE_CHANGED"
  | "SCHEMA_CHANGED_AFTER_PREVIEW"
  | "SELECTION_INVALID"
  | "DEPENDENCY_NOT_SELECTED";

export interface SchemaImportError {
  code: SchemaImportErrorCode;
  /** The `Errors[]` of the response as `{ propertyName, errorMessage }`. */
  entries: { propertyName: string; errorMessage: string }[];
}

const KNOWN_CODES: SchemaImportErrorCode[] = [
  "FILE_NOT_FOUND",
  "FILE_TOO_LARGE",
  "INVALID_FILE",
  "CONTENT_HASH_MISMATCH",
  "FILE_CHANGED",
  "SCHEMA_CHANGED_AFTER_PREVIEW",
  "SELECTION_INVALID",
  "DEPENDENCY_NOT_SELECTED",
];

// SELECTION_INVALID entry messages that are codes, not validator text.
const SELECTION_ENTRY_CODES = new Set(["SCHEMA_NOT_IN_FILE", "DUPLICATE_ITEM"]);

const entriesOf = (value: unknown): SchemaImportError["entries"] =>
  (Array.isArray(value) ? value : [])
    .filter(
      (entry): entry is Record<string, unknown> => typeof entry === "object" && entry !== null,
    )
    .map((entry) => ({
      propertyName: typeof entry.propertyName === "string" ? entry.propertyName : "",
      errorMessage: typeof entry.errorMessage === "string" ? entry.errorMessage : "",
    }));

/**
 * The code of a failed preview or apply request, or null for anything the dialog leaves to the generic toast.
 *
 * The HTTP client throws an `HttpError` whose `errors` is the response's `errors` array when it has one (as
 * every ServiceResponse does) and the whole body otherwise, so the `message` code is not always there. It is
 * used when present; otherwise the code is read from the status and the entries: a file-level entry
 * (`File`, `ContentHash`) on a 400 is the file's problem, any other entry on an apply 400 names a schema of
 * the selection. A DEPENDENCY_NOT_SELECTED entry carries the missing schema's name as its message, so an apply
 * 400 is read as one only when every entry's message is a schema of the reviewed file (`schemaNames`);
 * anything else (codes, validator text) is SELECTION_INVALID.
 */
export const readSchemaImportError = (
  error: unknown,
  stage: "preview" | "apply",
  schemaNames: readonly string[] = [],
): SchemaImportError | null => {
  if (typeof error !== "object" || error === null) return null;
  const { status, errors } = error as { status?: unknown; errors?: unknown };
  if (typeof status !== "number") return null;
  const body =
    !Array.isArray(errors) && typeof errors === "object" && errors !== null
      ? (errors as Record<string, unknown>)
      : null;
  const entries = entriesOf(body ? body.errors : errors);
  const message = typeof body?.message === "string" ? body.message : null;
  const known = KNOWN_CODES.find((code) => code === message);
  if (known) return { code: known, entries };

  if (status === 404) return { code: "FILE_NOT_FOUND", entries };
  if (status === 413) return { code: "FILE_TOO_LARGE", entries };
  if (status === 409) {
    return { code: entries.length > 0 ? "SCHEMA_CHANGED_AFTER_PREVIEW" : "FILE_CHANGED", entries };
  }
  if (status !== 400 || entries.length === 0) return null;
  if (entries.some((entry) => entry.propertyName === "ContentHash"))
    return { code: "CONTENT_HASH_MISMATCH", entries };
  if (entries.some((entry) => entry.propertyName === "File"))
    return { code: "INVALID_FILE", entries };
  if (
    stage === "preview" ||
    entries.some((entry) => entry.propertyName === "FileId" || entry.propertyName === "")
  ) {
    return null;
  }
  const names = new Set(schemaNames);
  return {
    code: entries.every((entry) => names.has(entry.errorMessage))
      ? "DEPENDENCY_NOT_SELECTED"
      : "SELECTION_INVALID",
    entries,
  };
};

const BLOCKED_ENTRY_PREFIX = "BLOCKED:";

/** The English message of an error the dialog shows inline, with its details (one line each). */
export const schemaImportErrorText = (
  error: SchemaImportError,
): { message: string; details: string[] } => {
  switch (error.code) {
    case "FILE_NOT_FOUND":
      return { message: t("ERROR_FILE_NOT_FOUND"), details: [] };
    case "FILE_TOO_LARGE":
      return { message: t("ERROR_FILE_TOO_LARGE"), details: [] };
    case "CONTENT_HASH_MISMATCH":
      return { message: t("ERROR_CONTENT_HASH_MISMATCH"), details: [] };
    case "INVALID_FILE":
      return {
        message: t("ERROR_INVALID_FILE"),
        details: error.entries.map((e) => e.errorMessage).filter(Boolean),
      };
    case "DEPENDENCY_NOT_SELECTED":
      return {
        message: t("ERROR_DEPENDENCY_NOT_SELECTED"),
        details: error.entries.map((e) =>
          t("ERROR_REQUIRES_NOT_SELECTED", { name: e.propertyName, required: e.errorMessage }),
        ),
      };
    case "SELECTION_INVALID":
      return {
        message: t("ERROR_SELECTION_INVALID"),
        details: error.entries
          .filter((e) => e.propertyName && !SELECTION_ENTRY_CODES.has(e.errorMessage))
          .map((e) =>
            e.errorMessage.startsWith(BLOCKED_ENTRY_PREFIX)
              ? t("ERROR_SCHEMA_BLOCKED", { name: e.propertyName })
              : t("ERROR_SCHEMA_DETAIL", { name: e.propertyName, detail: e.errorMessage }),
          ),
      };
    default:
      return { message: t("SCHEMAS_CHANGED_AFTER_REVIEW"), details: [] };
  }
};
