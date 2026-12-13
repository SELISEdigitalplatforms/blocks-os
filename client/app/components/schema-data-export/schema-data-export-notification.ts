/** The `Kind` that marks a `schema-export` notification as a schema data export (#345 §6.4). */
export const SCHEMA_DATA_EXPORT_KIND = "schema-data-export";

/** The parts of a data export notification the listener uses. */
export interface SchemaDataExportNotification {
  fileId: string;
  isSuccess: boolean;
}

type UnknownRecord = Record<string, unknown>;

const asRecord = (value: unknown): UnknownRecord | null => {
  if (typeof value === "string") {
    try {
      return asRecord(JSON.parse(value));
    } catch {
      return null;
    }
  }
  return value && typeof value === "object" && !Array.isArray(value)
    ? (value as UnknownRecord)
    : null;
};

/** The server writes PascalCase; a camelCase payload is read too. */
const read = (source: UnknownRecord, key: string): unknown =>
  source[key] ?? source[key.charAt(0).toLowerCase() + key.slice(1)];

/**
 * Reads a `schema-export` window event as the schema export modal does: `message.denormalizedPayload` (object or
 * JSON text), its `Message` or the payload itself. Returns null for anything that is not a data export with a file
 * id and a boolean `IsSuccess` (a schema export, malformed JSON, missing fields), without throwing (C7, C12).
 */
export const readSchemaDataExportNotification = (
  detail: unknown,
): SchemaDataExportNotification | null => {
  const root = asRecord(detail);
  const message = asRecord(root?.message ?? root?.Message);
  const denormalized = asRecord(message && read(message, "DenormalizedPayload"));
  if (!denormalized) return null;
  const payload = asRecord(denormalized.Message) ?? denormalized;
  const kind = read(payload, "Kind");
  const fileId = read(payload, "FileId");
  const isSuccess = read(payload, "IsSuccess");
  if (kind !== SCHEMA_DATA_EXPORT_KIND || typeof fileId !== "string" || !fileId) return null;
  if (typeof isSuccess !== "boolean") return null;
  return { fileId, isSuccess };
};
