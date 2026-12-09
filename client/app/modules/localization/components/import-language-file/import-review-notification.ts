/** What the worker says when it ends a review's analysis (#305 §6.4). */
export interface ImportReviewNotification {
  reviewId: string;
  isSuccess: boolean;
  fileId: string | null;
  errorCode: string | null;
}

/** The `Kind` of an analysis notification; import and export notifications have none. */
export const IMPORT_REVIEW_NOTIFICATION_KIND = "review";

const parseObject = (value: unknown): Record<string, unknown> | null => {
  if (!value) return null;
  if (typeof value === "object" && !Array.isArray(value)) return value as Record<string, unknown>;
  if (typeof value !== "string") return null;
  try {
    const parsed: unknown = JSON.parse(value);
    return parsed && typeof parsed === "object" && !Array.isArray(parsed)
      ? (parsed as Record<string, unknown>)
      : null;
  } catch {
    return null;
  }
};

const readString = (source: Record<string, unknown> | null, keys: readonly string[]) => {
  for (const key of keys) {
    const value = source?.[key];
    if (typeof value === "string" && value.trim()) return value;
  }
  return null;
};

const readBoolean = (source: Record<string, unknown> | null, keys: readonly string[]) => {
  for (const key of keys) {
    const value = source?.[key];
    if (typeof value === "boolean") return value;
    if (typeof value === "string" && ["true", "false"].includes(value.toLowerCase())) {
      return value.toLowerCase() === "true";
    }
  }
  return null;
};

/**
 * Reads a `language-import-export` notification that ends a review's analysis, or null for anything
 * else (an import's or an export's notification). The envelope arrives as objects or JSON strings, in
 * either casing, like the import notification's.
 */
export const parseImportReviewNotification = (data: unknown): ImportReviewNotification | null => {
  const root = parseObject(data);
  const wrapped = parseObject(root?.message ?? root?.Message);
  const notification = wrapped ?? root;
  const payload = parseObject(notification?.payload ?? notification?.Payload);
  const denormalized = parseObject(
    notification?.denormalizedPayload ??
      notification?.DenormalizedPayload ??
      root?.denormalizedPayload ??
      root?.DenormalizedPayload,
  );
  const message = parseObject(denormalized?.Message ?? denormalized?.message) ?? denormalized;
  if (readString(message, ["Kind", "kind"]) !== IMPORT_REVIEW_NOTIFICATION_KIND) return null;

  const reviewId =
    readString(message, ["ReviewId", "reviewId"]) ??
    readString(payload, ["responseKey", "ResponseKey"]) ??
    readString(notification, ["responseKey", "ResponseKey", "connectionId", "ConnectionId"]);
  if (!reviewId) return null;

  return {
    reviewId,
    isSuccess: readBoolean(message, ["IsSuccess", "isSuccess"]) ?? false,
    fileId: readString(message, ["FileId", "fileId"]),
    errorCode: readString(message, ["ErrorCode", "errorCode"]),
  };
};
