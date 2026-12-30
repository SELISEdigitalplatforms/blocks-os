import { tStatic } from "@seliseblocks/genesis-os";
import { IMPORT_REVIEW_MODULE } from "@/components/import-review/import-review.constants";
import { formatFileSize } from "@/components/import-review/import-file-parts";
import type {
  DataTransferError,
  PreviewWarning,
} from "@/components/import-review/data-transfer.types";
import { formatUiNumber } from "@/lib/ui-locale";

/*
 * English text for the shared transfer codes (story #258 S1, spec 6.4 and 6.8). Features word their own codes in
 * their own modules and may fall back to these functions.
 */

type Values = Record<string, unknown> | null | undefined;

const ERROR_CODES = new Set([
  "FILE_REQUIRED",
  "FILE_TOO_LARGE",
  "INVALID_FILE",
  "WRONG_FORMAT",
  "UNSUPPORTED_VERSION",
  "NO_ITEMS",
  "INVALID_CHOICES",
  "EXPORT_NO_ITEMS",
  "EXPORT_TOO_LARGE",
  "FILE_NOT_FOUND",
  "FILE_CHANGED",
  "CHANGED_AFTER_PREVIEW",
  "STORAGE_FAILED",
]);

const WARNING_CODES = new Set([
  "SECRET_MISSING",
  "SECRET_DUPLICATE",
  "SECRET_CHECK_UNAVAILABLE",
  "VALUE_MASKED",
  "VALUE_CLEARED",
  "LITERAL_CREDENTIAL",
  "SAME_NAME_EXISTS",
  "VALUE_DOES_NOT_FIT",
]);

const REASON_CODES = new Set([
  "REFERENCE_MISSING",
  "VALIDATION_FAILED",
  "CHOICE_NOT_ALLOWED",
  "CREATE_FAILED",
  "SKIPPED_BY_USER",
]);

const text = (value: unknown): string =>
  typeof value === "string" || typeof value === "number" || typeof value === "boolean"
    ? String(value)
    : "";

const count = (value: unknown): string =>
  typeof value === "number" && Number.isFinite(value) ? formatUiNumber(value) : text(value);

const size = (value: unknown): string =>
  typeof value === "number" && Number.isFinite(value) ? formatFileSize(value) : text(value);

/** The interpolation values of a code: sizes as B/KB/MB, numbers in the shown language, the rest as text. */
const interpolation = (code: string, values: Values, field?: string | null) => {
  const v = values ?? {};
  const max =
    code === "FILE_TOO_LARGE" || code === "EXPORT_TOO_LARGE" ? size(v.maxBytes) : count(v.max);
  return {
    max,
    count: count(v.count),
    expected: text(v.expected),
    actual: text(v.actual),
    name: text(v.name),
    kind: text(v.kind),
    field: field ?? text(v.field),
  };
};

const word = (key: string, code: string, values: Values, field?: string | null) =>
  tStatic(IMPORT_REVIEW_MODULE, key, interpolation(code, values, field));

/** The text of a refused request (or of an export job that failed with a shared code). */
export const transferErrorText = (error: DataTransferError): string =>
  ERROR_CODES.has(error.code)
    ? word(`TRANSFER_ERROR.${error.code}`, error.code, error.values)
    : tStatic(IMPORT_REVIEW_MODULE, "TRANSFER_ERROR.UNKNOWN");

/** The text of a preview warning. */
export const transferWarningText = (warning: PreviewWarning): string =>
  WARNING_CODES.has(warning.code)
    ? word(`TRANSFER_WARNING.${warning.code}`, warning.code, warning.values, warning.field)
    : tStatic(IMPORT_REVIEW_MODULE, "TRANSFER_WARNING.UNKNOWN");

/**
 * The text of a row reason code (a blocked preview row, a failed or skipped result row). A request-error code used as
 * a job reason (e.g. EXPORT_TOO_LARGE) gets its error text.
 */
export const transferReasonText = (code: string, values?: Values): string => {
  if (REASON_CODES.has(code)) return word(`TRANSFER_REASON.${code}`, code, values);
  if (ERROR_CODES.has(code)) return word(`TRANSFER_ERROR.${code}`, code, values);
  return tStatic(IMPORT_REVIEW_MODULE, "TRANSFER_REASON.UNKNOWN");
};
