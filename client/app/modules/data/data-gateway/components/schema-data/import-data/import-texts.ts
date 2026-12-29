import type { DataImportResult } from "@/modules/data/data-gateway/models/data-import";
import type { UploadFailure } from "@/modules/data/data-gateway/components/schema-data/import-data/upload-import-file";

/** The i18n module of every import text (C17). */
export const DATA_IMPORT_MODULE = "data.gateway.schema";

/** The key of an import text in {@link DATA_IMPORT_MODULE}. */
export const importKey = (key: string): string => `DATA_IMPORT.${key}`;

/**
 * How the endpoint refused to start the import (§6.5). The shared HTTP client keeps only the status, so the codes are
 * read from it; the two 404s (SCHEMA_NOT_LIVE, FILE_NOT_FOUND) are told apart afterwards by reading the file (Q1).
 * 401 after the client's own sign-in handling, 400, 500 and no answer are all "failed" (Q3).
 */
export type StartRefusal =
  "atomic-not-supported" | "not-found" | "file-too-large" | "not-allowed" | "failed";

export function startRefusalOf(error: unknown): StartRefusal {
  const status =
    typeof error === "object" && error !== null
      ? (error as { status?: unknown }).status
      : undefined;
  switch (status) {
    case 501:
      return "atomic-not-supported";
    case 404:
      return "not-found";
    case 413:
      return "file-too-large";
    case 403:
      return "not-allowed";
    default:
      return "failed";
  }
}

/** The text key of an endpoint refusal; a 404 is SCHEMA_NOT_LIVE when the file can still be read, else FILE_NOT_FOUND. */
export function startRefusalKey(
  refusal: StartRefusal | "schema-not-live" | "file-not-found",
): string {
  const keys: Record<typeof refusal, string> = {
    "atomic-not-supported": "ATOMIC_NOT_SUPPORTED",
    "schema-not-live": "START_SCHEMA_NOT_LIVE",
    "file-not-found": "START_FILE_NOT_FOUND",
    // Only reached when the file could not be checked at all; the file read decides in every other case.
    "not-found": "START_FILE_NOT_FOUND",
    "file-too-large": "FILE_TOO_LARGE",
    "not-allowed": "START_NOT_ALLOWED",
    failed: "START_FAILED",
  };
  return importKey(keys[refusal]);
}

/** The text key of an upload failure (§6.3). */
export function uploadFailureKey(reason: UploadFailure): string {
  const keys: Record<UploadFailure, string> = {
    "storage-limit": "STORAGE_LIMIT",
    forbidden: "UPLOAD_FORBIDDEN",
    refused: "UPLOAD_REFUSED",
    "upload-failed": "UPLOAD_FAILED",
  };
  return importKey(keys[reason]);
}

const JOB_FAILURE_KEYS: Readonly<Record<string, string>> = {
  INVALID_FILE: "FAILURE_INVALID_FILE",
  EXPORT_SCHEMA_MISMATCH: "FAILURE_EXPORT_SCHEMA",
  EXPORT_VERSION_NOT_SUPPORTED: "FAILURE_EXPORT_VERSION",
  FILE_NOT_FOUND: "FAILURE_FILE_NOT_FOUND",
  FILE_TOO_LARGE: "FAILURE_FILE_TOO_LARGE",
  SCHEMA_NOT_LIVE: "FAILURE_SCHEMA_NOT_LIVE",
  ATOMIC_NOT_SUPPORTED: "ATOMIC_NOT_SUPPORTED",
  TRANSACTION_CONFLICT: "FAILURE_TRANSACTION_CONFLICT",
  TRANSACTION_TIMEOUT: "FAILURE_TRANSACTION_TIMEOUT",
  TRANSACTION_TOO_LARGE: "FAILURE_TRANSACTION_TOO_LARGE",
  TRANSACTION_OUTCOME_UNKNOWN: "FAILURE_TRANSACTION_OUTCOME_UNKNOWN",
};

/** The text key of a job-level failure code; IMPORT_FAILED, an unknown or a missing code read as IMPORT_FAILED. */
export function jobFailureKey(code: string | null): string {
  return importKey((code && JOB_FAILURE_KEYS[code]) || "FAILURE_IMPORT_FAILED");
}

/** True when the failure lists record errors (validation), false for a job-level failure. */
export const isValidationFailure = (result: DataImportResult): boolean =>
  result.errorCode === "VALIDATION_FAILED" && result.errors.length > 0;

type Translate = (key: string, values?: Record<string, string | number>) => string;

/** One record error as `Record {n} · {field} · {message}`; the record and field parts are left out when null. */
export function formatRecordError(
  error: DataImportResult["errors"][number],
  t: Translate,
  formatNumber: (value: number) => string,
): string {
  const parts: string[] = [];
  if (error.record !== null)
    parts.push(t(importKey("RECORD_NUMBER"), { record: formatNumber(error.record) }));
  if (error.field !== null) parts.push(error.field);
  parts.push(error.message);
  return parts.join(" · ");
}

/** The message of a success: how many records were imported, and how many of an export file already existed. */
export function successMessage(
  result: DataImportResult,
  t: Translate,
  formatNumber: (value: number) => string,
): string {
  const { importedCount, skippedCount } = result;
  let imported: string;
  if (importedCount === 0 && skippedCount > 0) imported = t(importKey("NO_NEW_RECORDS"));
  else if (importedCount === 1) imported = t(importKey("ONE_RECORD_IMPORTED"));
  else imported = t(importKey("RECORDS_IMPORTED"), { count: formatNumber(importedCount) });
  if (skippedCount === 0) return imported;
  const skipped =
    skippedCount === 1
      ? t(importKey("ONE_RECORD_SKIPPED"))
      : t(importKey("RECORDS_SKIPPED"), { count: formatNumber(skippedCount) });
  return `${imported} ${skipped}`;
}

/** The first message of a failure, for its toast: the first record error, or the job-level code's text. */
export function firstFailureMessage(
  result: DataImportResult,
  t: Translate,
  formatNumber: (value: number) => string,
): string {
  return isValidationFailure(result)
    ? formatRecordError(result.errors[0], t, formatNumber)
    : t(jobFailureKey(result.errorCode));
}
