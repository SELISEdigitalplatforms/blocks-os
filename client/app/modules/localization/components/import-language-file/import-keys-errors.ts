import { tStatic } from "@seliseblocks/genesis-os/i18n";

const MODULE = "localization.tools";
const t = (key: string, options?: Readonly<Record<string, string | number>>) =>
  tStatic(MODULE, `IMPORT_KEYS_DIALOG.${key}`, options);

/** The most problem lines the dialog lists under a file error (SPEC20 returns at most 20). */
export const MAX_PROBLEMS = 20;

/** The codes of `UilmImportPreview`, `UilmImportReviewKeys` and `UilmImport` (SPEC20 §6.2–§6.6). */
export const IMPORT_KEYS_ERROR_CODES = [
  "FILE_ID_REQUIRED",
  "FILE_NOT_FOUND",
  "FILE_DOWNLOAD_FAILED",
  "FILE_TOO_LARGE",
  "UNSUPPORTED_FILE_TYPE",
  "INVALID_FILE",
  "MISSING_COLUMNS",
  "EMPTY_FILE",
  "TOO_MANY_KEYS",
  "INVALID_REQUEST",
  "REVIEW_NOT_FOUND",
  "REVIEW_FILE_MISMATCH",
  "REVIEW_ALREADY_APPLIED",
  "REVIEW_MISMATCH",
  "FILE_CHANGED",
  "KEYS_CHANGED_AFTER_REVIEW",
  "NOTHING_TO_IMPORT",
  "IMPORT_FAILED",
  "ANALYSIS_TIMED_OUT",
  "XLF_LANGUAGE_REQUIRED",
  "XLF_LANGUAGE_UNKNOWN",
  "XLF_MODULE_REQUIRED",
  "XLF_MODULE_NOT_FOUND",
  "XLF_REVIEW_REQUIRED",
] as const;

export type ImportKeysErrorCode = (typeof IMPORT_KEYS_ERROR_CODES)[number];

/** Preview codes shown inline under the dropzone, with the file kept (SPEC21 C2). */
export const FILE_ERROR_CODES: ReadonlySet<ImportKeysErrorCode> = new Set([
  "FILE_TOO_LARGE",
  "UNSUPPORTED_FILE_TYPE",
  "INVALID_FILE",
  "MISSING_COLUMNS",
  "EMPTY_FILE",
  "TOO_MANY_KEYS",
  "FILE_NOT_FOUND",
  "FILE_ID_REQUIRED",
  "IMPORT_FAILED",
  "ANALYSIS_TIMED_OUT",
]);

/** Apply codes that mean the review is stale: toast, then review again (SPEC21 C4). */
export const CHANGED_AFTER_REVIEW_CODES: ReadonlySet<ImportKeysErrorCode> = new Set([
  "FILE_CHANGED",
  "KEYS_CHANGED_AFTER_REVIEW",
]);

export interface ImportKeysProblem {
  row: number | null;
  message: string;
}

export interface ImportKeysError {
  code: ImportKeysErrorCode;
  problems: ImportKeysProblem[];
}

/**
 * Where an error was answered; decides what an error without a known code means. `analysis` is a
 * review whose background analysis ended `failed` (#305 §6.4).
 */
export type ImportKeysStage = "preview" | "analysis" | "page" | "apply";

/** What the dialog does with an error. */
export type ImportKeysErrorPlacement =
  "file-inline" | "toast" | "re-review" | "expired" | "already-applied" | "review-inline";

const isRecord = (value: unknown): value is Record<string, unknown> =>
  typeof value === "object" && value !== null && !Array.isArray(value);

const KNOWN = new Set<string>(IMPORT_KEYS_ERROR_CODES);
const isKnownCode = (value: unknown): value is ImportKeysErrorCode =>
  typeof value === "string" && KNOWN.has(value);

/** The XLF settings field a refused preview names (spec #416 §6.7): its `errors` key, then the field. */
const XLF_FIELDS: Readonly<Record<string, "language" | "module">> = {
  XlfLanguage: "language",
  XlfModule: "module",
};

/** A refused preview's XLF field and its text (spec #416 §6.7), or null when no XLF field is named. */
export const readXlfFieldError = (
  error: unknown,
): { field: "language" | "module"; message: string } | null => {
  if (!isRecord(error) || !isRecord(error.errors)) return null;
  for (const [key, value] of Object.entries(error.errors)) {
    const field = XLF_FIELDS[key];
    if (!field || !isKnownCode(value)) continue;
    // The module field's INVALID_REQUEST is a module choice the server does not take (both, or a bad name).
    const message =
      value === "INVALID_REQUEST" ? t("ERROR_XLF_MODULE_INVALID") : t(`ERROR_${value}`);
    return { field, message };
  }
  return null;
};

const parseMaybeJson = (value: unknown): unknown => {
  if (typeof value !== "string") return value;
  try {
    return JSON.parse(value);
  } catch {
    return value;
  }
};

const readProblems = (value: unknown): ImportKeysProblem[] => {
  const list = parseMaybeJson(value);
  if (!Array.isArray(list)) return [];
  return list
    .map((item): ImportKeysProblem | null => {
      if (typeof item === "string") return { row: null, message: item };
      if (!isRecord(item)) return null;
      const message = item.message ?? item.Message;
      const row = item.row ?? item.Row;
      if (typeof message !== "string") return null;
      return { row: typeof row === "number" ? row : null, message };
    })
    .filter((item): item is ImportKeysProblem => item !== null)
    .slice(0, MAX_PROBLEMS);
};

/** The first known code among the `errors` values (`{ FileId: "TOO_MANY_KEYS" }`), if any. */
const codeOf = (errors: Record<string, unknown>): ImportKeysErrorCode | null => {
  for (const [key, value] of Object.entries(errors)) {
    if (key === "problems" || key === "Problems") continue;
    const values = Array.isArray(value) ? value : [value];
    const known = values.find(isKnownCode);
    if (known) return known;
  }
  return null;
};

/**
 * The code and problem lines of a failed import request, or null when it is not one of the codes the
 * dialog handles (a network failure, a Storage failure, a 5xx): those go to the generic error toast.
 *
 * The HTTP client throws `{ status, errors }`, where `errors` is the body's `errors` map when there is
 * one and the whole body otherwise. The problems are read from either place.
 */
export const readImportKeysError = (
  error: unknown,
  stage: ImportKeysStage,
): ImportKeysError | null => {
  if (!isRecord(error)) return null;
  const status = typeof error.status === "number" ? error.status : null;
  const errors = isRecord(error.errors) ? error.errors : null;
  const problems = readProblems(
    errors?.problems ?? errors?.Problems ?? error.problems ?? error.Problems,
  );
  const code = errors ? codeOf(errors) : null;
  if (code) return { code, problems };
  if (status === null) return null;
  // Fallbacks by status, for a body without a code.
  if (status === 413) return { code: "FILE_TOO_LARGE", problems };
  if (status === 404) {
    return { code: stage === "preview" ? "FILE_NOT_FOUND" : "REVIEW_NOT_FOUND", problems };
  }
  if (status === 409 && stage === "apply") return { code: "KEYS_CHANGED_AFTER_REVIEW", problems };
  return null;
};

/** What the dialog does with a code at a stage (SPEC21 §6 error mapping). */
export const placementOf = (
  code: ImportKeysErrorCode,
  stage: ImportKeysStage,
): ImportKeysErrorPlacement => {
  if (stage === "preview") return FILE_ERROR_CODES.has(code) ? "file-inline" : "toast";
  // A failed analysis always goes back to the file step with its reason (#305 §4 Failed, H14).
  if (stage === "analysis") return "file-inline";
  if (code === "REVIEW_NOT_FOUND") return "expired";
  if (stage === "page") return "toast";
  if (CHANGED_AFTER_REVIEW_CODES.has(code)) return "re-review";
  if (code === "REVIEW_ALREADY_APPLIED") return "already-applied";
  return "review-inline";
};

const problemLine = (code: ImportKeysErrorCode, problem: ImportKeysProblem) =>
  // A missing-columns problem names the column; its row is always the header.
  problem.row === null || code === "MISSING_COLUMNS"
    ? problem.message
    : t("PROBLEM_ROW", { row: problem.row, message: problem.message });

/** The message of an error shown inline, with its problem lines. */
export const importKeysErrorText = (
  error: ImportKeysError,
): { message: string; details: string[] } => ({
  message: t(`ERROR_${error.code}`),
  details: error.problems.slice(0, MAX_PROBLEMS).map((problem) => problemLine(error.code, problem)),
});

/**
 * The code and problem lines of a `failed` review (#305 §6.3): `errorCode` and `problems`, else the
 * `errors` map as a refused preview carries them. A code the dialog does not know reads as IMPORT_FAILED.
 */
export const readReviewFailure = (review: {
  errorCode?: string | null;
  problems?: unknown;
  errors?: unknown;
}): ImportKeysError => {
  const errors = isRecord(review.errors) ? review.errors : null;
  const code =
    (isKnownCode(review.errorCode) ? review.errorCode : null) ??
    (errors ? codeOf(errors) : null) ??
    "IMPORT_FAILED";
  const problems = readProblems(review.problems ?? errors?.problems ?? errors?.Problems);
  return { code, problems };
};

/** The Storage reasons of a file over the project's storage limit (refused at presign or completion). */
const STORAGE_SIZE_REASONS = new Set([
  "actual_size_exceeds_maximum_allowed",
  "declared_size_exceeds_maximum_allowed",
]);

const mentionsStorageSizeReason = (value: unknown): boolean => {
  if (typeof value === "string") return STORAGE_SIZE_REASONS.has(value);
  if (Array.isArray(value)) return value.some(mentionsStorageSizeReason);
  if (isRecord(value)) return Object.values(value).some(mentionsStorageSizeReason);
  return false;
};

/** Whether an upload failure is Storage refusing the file for its size (#305 C11). */
export const isStorageSizeRefusal = (error: unknown): boolean =>
  error instanceof Error
    ? STORAGE_SIZE_REASONS.has(error.message)
    : mentionsStorageSizeReason(error);

/** Bytes in one MB, as the limits count them. */
export const BYTES_PER_MB = 1024 * 1024;

/** A size in whole MB for a limit text, rounded down (one decimal below 1 MB). */
export const toLimitMb = (bytes: number): number =>
  bytes >= BYTES_PER_MB
    ? Math.floor(bytes / BYTES_PER_MB)
    : Math.floor((bytes / BYTES_PER_MB) * 10) / 10;

/**
 * The inline text of a file over the project's storage limit, naming the limit when it is known
 * (#305 §4 Step 1, C11).
 */
export const storageLimitErrorText = (
  storageLimitBytes: number | null,
): { message: string; details: string[] } => ({
  message:
    storageLimitBytes === null
      ? t("ERROR_STORAGE_LIMIT_UNKNOWN")
      : t("ERROR_STORAGE_LIMIT", { size: toLimitMb(storageLimitBytes) }),
  details: [],
});

/** The worker's `Result.errorCode` values (SPEC20 §6.7) that have their own text. */
const RESULT_ERROR_CODES = new Set([
  "FILE_NOT_FOUND",
  "FILE_DOWNLOAD_FAILED",
  "FILE_TOO_LARGE",
  "UNSUPPORTED_FILE_TYPE",
  "INVALID_FILE",
  "MISSING_COLUMNS",
  "EMPTY_FILE",
  "TOO_MANY_KEYS",
  "FILE_CHANGED",
  "KEYS_CHANGED_AFTER_REVIEW",
  "PARTIALLY_APPLIED",
  "IMPORT_FAILED",
  "XLF_REVIEW_REQUIRED",
]);

/**
 * The text of a failed review in the page's toast (#305 §4 Page notice): the result text of its code,
 * or the file step's text for a code that has no result text, or the generic failure text.
 */
export const reviewFailureToastText = (errorCode: string | null | undefined): string => {
  if (errorCode && RESULT_ERROR_CODES.has(errorCode)) return t(`RESULT_ERROR_${errorCode}`);
  if (isKnownCode(errorCode)) return t(`ERROR_${errorCode}`);
  return t("RESULT_ERROR_GENERIC");
};

/** The text of a failed import's `Result.errorCode`, or the generic failure text. */
export const importResultErrorText = (errorCode: string | null | undefined): string =>
  t(
    errorCode && RESULT_ERROR_CODES.has(errorCode)
      ? `RESULT_ERROR_${errorCode}`
      : "RESULT_ERROR_GENERIC",
  );
