import { isFeatureAccessDenied } from "@/lib/feature-access/access-denied";

/**
 * A refusal the upload window itself worked out (size limit, SFTP refusal, no upload link, the
 * reason of an `isSuccess: false` answer). Its message is already the text to show.
 */
export class UploadReasonError extends Error {
  constructor(reason: string) {
    super(reason);
    this.name = "UploadReasonError";
  }
}

/** A failure of the file transfer to the storage provider, which is not the console's server. */
export class StorageTransferError extends Error {
  readonly failure: unknown;

  constructor(failure: unknown) {
    super("storage_transfer_failed");
    this.name = "StorageTransferError";
    this.failure = failure;
  }
}

/** What a failed upload tells the person; the window turns it into the text (§6.1.2). */
export type UploadFailure =
  | { kind: "reason"; text: string }
  | { kind: "connection" }
  | { kind: "access" }
  | { kind: "unknown" };

/** Server codes that the window already has a text for. */
export const UPLOAD_SIZE_CODES: readonly string[] = [
  "declared_size_exceeds_maximum_allowed",
  "actual_size_exceeds_maximum_allowed",
  "request_body_exceeds_maximum_allowed",
];
export const UPLOAD_SFTP_CODE = "file_upload_to_sftp_failed";

/** The HTTP client's own filler texts, which say nothing about the failure. */
const FILLERS = new Set(["Request failed", "Something went wrong"]);

type FailedRequest = { status: number; errors: unknown };

/** An `HttpError`, recognised by its fields rather than by its class. */
const isFailedRequest = (error: unknown): error is FailedRequest =>
  typeof error === "object" &&
  error !== null &&
  typeof (error as { status?: unknown }).status === "number" &&
  "errors" in error;

const isRecord = (value: unknown): value is Record<string, unknown> =>
  typeof value === "object" && value !== null && !Array.isArray(value);

/** A text that can be shown as the server's reason. */
export const isUsableText = (value: unknown): value is string => {
  if (typeof value !== "string") return false;
  const text = value.trim();
  return (
    text.length > 0 &&
    !text.includes("://") &&
    !text.startsWith("{") &&
    !text.startsWith("[") &&
    !/^\d+$/.test(text) &&
    !FILLERS.has(text)
  );
};

/** The first usable text of a value that is a text or a list of texts. */
const firstUsable = (value: unknown): string | undefined => {
  if (isUsableText(value)) return value.trim();
  if (Array.isArray(value)) return value.find(isUsableText)?.trim();
  return undefined;
};

/** The first usable text among the values of an object (or of a list), in order. */
const firstUsableValue = (value: unknown): string | undefined => {
  if (Array.isArray(value)) return firstUsable(value);
  if (!isRecord(value)) return firstUsable(value);
  for (const item of Object.values(value)) {
    const text = firstUsable(item);
    if (text) return text;
  }
  return undefined;
};

const isProblemAnswer = (errors: Record<string, unknown>): boolean =>
  typeof errors.title === "string" && typeof errors.status === "number";

/** Rule 5: the server's reason, or undefined when it gave none that can be shown. */
const serverReason = (errors: unknown): string | undefined => {
  if (!isRecord(errors)) return firstUsable(errors);
  if ("Errors" in errors || "errors" in errors) {
    return firstUsableValue(errors.Errors ?? errors.errors);
  }
  if (isProblemAnswer(errors)) {
    // A 500 always carries the same filler; type, title and instance are never reasons.
    return (errors.status as number) < 500 ? firstUsable(errors.detail) : undefined;
  }
  if ("isSuccess" in errors || "IsSuccess" in errors) return firstUsable(errors.message);
  return firstUsableValue(errors);
};

/** Rule 2: the request never got a readable answer. */
const isConnectionFailure = ({ status, errors }: FailedRequest): boolean => {
  if (status >= 200 && status <= 299) return true;
  if (!isRecord(errors)) return false;
  return typeof errors.general === "string" && errors.general === errors.message;
};

/**
 * Turns a caught upload error into what the person is told (spec §6.1.2, rules 1 to 7). Never
 * reads the `message` of an `HttpError`: it is the JSON of its errors.
 */
export const readUploadError = (error: unknown): UploadFailure => {
  if (error instanceof UploadReasonError) return { kind: "reason", text: error.message };

  const transfer = error instanceof StorageTransferError;
  const failure = transfer ? error.failure : error;
  if (!isFailedRequest(failure)) return { kind: "unknown" };
  if (isConnectionFailure(failure)) return { kind: "connection" };
  // The provider's answer is not the console's server: its content and its 403 are not read.
  if (transfer) return { kind: "unknown" };
  if (isFeatureAccessDenied(failure.errors)) return { kind: "access" };

  const reason = serverReason(failure.errors);
  if (reason) return { kind: "reason", text: reason };
  if (failure.status === 403) return { kind: "access" };
  return { kind: "unknown" };
};
