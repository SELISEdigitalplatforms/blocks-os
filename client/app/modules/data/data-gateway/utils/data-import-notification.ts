import type { DataImportResult } from "@/modules/data/data-gateway/models/data-import";

const isRecord = (value: unknown): value is Record<string, unknown> =>
  typeof value === "object" && value !== null && !Array.isArray(value);

const countOf = (value: unknown): number =>
  typeof value === "number" && Number.isFinite(value) && value > 0 ? Math.floor(value) : 0;

const textOrNull = (value: unknown): string | null =>
  typeof value === "string" && value.length > 0 ? value : null;

const recordNumberOf = (value: unknown): number | null =>
  typeof value === "number" && Number.isInteger(value) && value > 0 ? value : null;

/** The payload object of a notification: `message.denormalizedPayload`, a JSON string or object, possibly in `Message`. */
function payloadOf(notificationData: unknown): Record<string, unknown> | null {
  const message = isRecord(notificationData) ? notificationData.message : undefined;
  const raw = isRecord(message) ? message.denormalizedPayload : undefined;
  if (!raw) return null;
  let parsed: unknown = raw;
  if (typeof raw === "string") {
    try {
      parsed = JSON.parse(raw);
    } catch {
      return null;
    }
  }
  if (!isRecord(parsed)) return null;
  const inner = parsed.Message;
  return isRecord(inner) ? inner : parsed;
}

/**
 * The result of a `data-import` notification (#385 §6.4), or null when the notification has no payload, an
 * unreadable payload or no correlation id. Never throws: a notification the tab cannot read is ignored (C7).
 */
export function parseDataImportNotification(notificationData: unknown): DataImportResult | null {
  const payload = payloadOf(notificationData);
  if (!payload) return null;
  const correlationId = textOrNull(payload.CorrelationId);
  if (!correlationId || typeof payload.IsSuccess !== "boolean") return null;

  const errors = (Array.isArray(payload.Errors) ? payload.Errors : [])
    .filter(isRecord)
    .map((error) => ({
      record: recordNumberOf(error.Record),
      field: textOrNull(error.Field),
      message: typeof error.Message === "string" ? error.Message : "",
    }));

  return {
    isSuccess: payload.IsSuccess,
    correlationId,
    fileId: typeof payload.FileId === "string" ? payload.FileId : "",
    importedCount: countOf(payload.ImportedCount),
    skippedCount: countOf(payload.SkippedCount),
    errorCode: textOrNull(payload.ErrorCode),
    totalErrorCount: Math.max(countOf(payload.TotalErrorCount), errors.length),
    errors,
  };
}
