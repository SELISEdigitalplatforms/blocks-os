/** The import's own size limit (#385: `FILE_TOO_LARGE` above it). */
export const IMPORT_MAX_FILE_BYTES = 10_485_760;
/** The most records one import takes. */
export const IMPORT_MAX_RECORDS = 1000;
/** Storage's default upload limit when the configuration sets none (`Constants.DefaultMaxFileSizeInBytes`). */
export const STORAGE_DEFAULT_MAX_BYTES = 5_242_880;
/** No configuration raises Storage's upload limit above this (`Constants.MaxUploadSizeInBytes`). */
export const STORAGE_MAX_BYTES_CEILING = 104_857_600;

/** What the schema data export writes at the top of its file (`SchemaDataExportService`). */
export const EXPORT_FORMAT = "blocks.data.schema-data-export";
export const EXPORT_FORMAT_VERSION = 1;

/** The Storage configuration the import uploads with (the presign's `configurationName`). */
const DEFAULT_CONFIGURATION_NAME = "default";

/** A browser check that failed: the text key (under `DATA_IMPORT.`) and its values. */
export type FileCheckFailure = { key: string; values?: { count: number; max: number } };

export type FileCheckResult = { ok: true } | ({ ok: false } & FileCheckFailure);

const fail = (key: string, values?: FileCheckFailure["values"]): FileCheckResult => ({
  ok: false,
  key,
  values,
});

/**
 * The upload limit of the configuration named "Default" (trimmed, any case): its `maxFileSizeInBytes`, Storage's default
 * when absent or not positive, capped at the platform ceiling (T3).
 */
export function storageLimitOf(
  configurations: readonly { name?: string | null; maxFileSizeInBytes?: number }[],
): number {
  const configured = configurations.find(
    (configuration) => configuration.name?.trim().toLowerCase() === DEFAULT_CONFIGURATION_NAME,
  )?.maxFileSizeInBytes;
  const limit = configured && configured > 0 ? configured : STORAGE_DEFAULT_MAX_BYTES;
  return Math.min(limit, STORAGE_MAX_BYTES_CEILING);
}

/** The file's text without a leading byte order mark. */
async function textOf(file: File): Promise<string> {
  const text = await file.text();
  return text.startsWith("\uFEFF") ? text.slice(1) : text;
}

/**
 * The records of a parsed file: the file itself when it is an array, or the `records` of a data export of this schema.
 * Otherwise the text key of why it has none. The server makes the same checks.
 */
function recordsOf(value: unknown, schemaName: string): unknown[] | string {
  if (Array.isArray(value)) return value;
  if (typeof value !== "object" || value === null) return "CHECK_NOT_AN_ARRAY";
  const file = value as Record<string, unknown>;
  if (file.format !== EXPORT_FORMAT) return "CHECK_NOT_AN_ARRAY";
  if (file.formatVersion !== EXPORT_FORMAT_VERSION) return "CHECK_EXPORT_VERSION";
  if (file.schemaName !== schemaName) return "CHECK_EXPORT_SCHEMA";
  return Array.isArray(file.records) ? file.records : "CHECK_NOT_AN_ARRAY";
}

/**
 * The browser checks of §6.2 in their order; the first failure is returned and nothing is sent. `storageLimit` is null
 * when the storage configurations could not be read: the storage check is then skipped and the presign enforces it.
 * The records' contents are not checked here (the server validates them).
 */
export async function checkImportFile(
  file: File | null,
  storageLimit: number | null,
  schemaName: string,
): Promise<FileCheckResult> {
  if (!file?.name.toLowerCase().endsWith(".json")) return fail("CHECK_ONE_JSON_FILE");
  if (file.size > IMPORT_MAX_FILE_BYTES) return fail("FILE_TOO_LARGE");
  if (storageLimit !== null && file.size > storageLimit) return fail("STORAGE_LIMIT");

  let value: unknown;
  try {
    value = JSON.parse(await textOf(file));
  } catch {
    return fail("CHECK_INVALID_JSON");
  }
  const records = recordsOf(value, schemaName);
  if (typeof records === "string") return fail(records);
  if (records.length === 0) return fail("CHECK_NO_RECORDS");
  if (records.length > IMPORT_MAX_RECORDS) {
    return fail("CHECK_TOO_MANY_RECORDS", { count: records.length, max: IMPORT_MAX_RECORDS });
  }
  return { ok: true };
}
