import { tStatic } from "@seliseblocks/genesis-os/i18n";

const MODULE = "localization.tools";

/** Request codes the dialog shows in step 3 (SPEC24 §6.3). */
export const DIALOG_ERROR_CODES = [
  "UNSUPPORTED_OUTPUT_TYPE",
  "INVALID_DATE_RANGE",
  "NO_KNOWN_LANGUAGES",
  "NO_DEFAULT_LANGUAGE",
] as const;

/** Job codes a finished export can carry (SPEC23 §6.6). */
export const JOB_ERROR_CODES = [
  "NO_DEFAULT_LANGUAGE",
  "NO_TARGET_LANGUAGES",
  "REFERENCE_FILE_NOT_FOUND",
  "REFERENCE_FILE_INVALID",
  "REFERENCE_LANGUAGE_COLLISION",
  "XLSX_CELL_TOO_LONG",
  "UPLOAD_FAILED",
  "RECORD_FAILED",
  "QUEUE_FAILED",
  "EXPORT_TIMED_OUT",
  "INTERNAL_ERROR",
  "UNSUPPORTED_OUTPUT_TYPE",
] as const;

const KNOWN_CODES = new Set<string>([...DIALOG_ERROR_CODES, ...JOB_ERROR_CODES]);

const textOf = (code: string) => tStatic(MODULE, `EXPORT_ERRORS.${code}`);

type UnknownRecord = Record<string, unknown>;
const isRecord = (value: unknown): value is UnknownRecord =>
  typeof value === "object" && value !== null && !Array.isArray(value);

/** The HTTP status of a failed request (the HTTP client's `HttpError.status`), if any. */
export const errorStatus = (error: unknown): number | undefined => {
  if (!isRecord(error)) return undefined;
  const status = Number(error.status ?? error.statusCode);
  return Number.isFinite(status) ? status : undefined;
};

/** The first known export code in a 400 answer (`errors: { <field>: <CODE> }`), if any. */
export const exportErrorCode = (error: unknown): string | undefined => {
  if (!isRecord(error)) return undefined;
  const errors = isRecord(error.errors) ? error.errors : undefined;
  return Object.values(errors ?? {}).find(
    (v): v is string => typeof v === "string" && KNOWN_CODES.has(v),
  );
};

/** Step 3's text for a failed export request: the mapped code, or the generic "could not be started". */
export const dialogErrorText = (error: unknown): { code?: string; text: string } => {
  const code = exportErrorCode(error);
  return code
    ? { code, text: textOf(code) }
    : { text: tStatic(MODULE, "EXPORT_ERRORS.START_FAILED") };
};

/**
 * The reason shown for a failed export: the server's own message, else the text for its code,
 * else the generic "The export failed. Try again."
 */
export const jobErrorText = (code?: string | null, message?: string | null): string => {
  if (message?.trim()) return message.trim();
  if (code && KNOWN_CODES.has(code)) return textOf(code);
  return tStatic(MODULE, "EXPORT_ERRORS.FAILED");
};
