import { guideText, withText } from "@/modules/logic/function-app/utils/guide-text";

/**
 * What the platform's error codes mean in plain words, for the Runs panel, the Logs panel and the ctx reference.
 * The codes are the SDK's `FnErrorCode`; a code without an entry shows the generic sentence. The words are
 * `GUIDE_ERR.<CODE>_PLAIN` and `GUIDE_ERR.<CODE>_FIX`, read in the shown language each time they are used.
 */
export interface IErrorHelp {
  /** One plain sentence about what happened. */
  plain: string;
  /** What the author can do. */
  fix: string;
}

/** Codes that have their own words. */
const ERROR_CODES: readonly string[] = [
  "FN_NO_KEY", "FN_NO_TOKEN", "FN_BAD_TOKEN", "FN_WRONG_TENANT", "FN_ORIGIN_NOT_ALLOWED", "FN_ACCESS_CHANGED", "FN_TENANT_PAUSED", "FN_WAKING",
  "FN_DB_QUOTA", "FN_DB_LIMIT", "FN_DB_RATE_LIMIT", "FN_DB_UNSAFE_INPUT", "FN_FORBIDDEN", "FN_NOT_FOUND", "FN_ROUTE_NOT_FOUND", "FN_INVALID_INPUT",
  "FN_BODY_TOO_LARGE", "FN_RATE_LIMIT", "FN_TENANT_DISABLED", "FN_FUNCTION_PAUSED", "FN_MIDDLEWARE_TIMEOUT", "FN_RESOURCE_TIMEOUT",
  "FN_RESOURCE_BUSY", "FN_RESOURCE_ERROR", "FN_CACHE_INVALID", "FN_SECRET_NOT_FOUND", "FN_SECRET_INVALID", "FN_IPC_TOO_LARGE", "FN_IPC_UNKNOWN_OP",
  "FN_IPC_BAD_MESSAGE", "FN_DB_INVALID", "FN_DB_FORBIDDEN", "FN_DB_SYSTEM_COLLECTION", "FN_DB_UNAVAILABLE", "FN_DB_TOO_LARGE", "FN_DB_TX_EXPIRED",
  "FN_DB_DUPLICATE_KEY", "FN_CHANNELS_INVALID", "FN_QUEUE_INVALID", "FN_BAD_ITEM", "FN_UNKNOWN_FUNCTION", "FN_STUCK", "FN_BLOCKS_INVALID",
  "FN_BLOCKS_UNAVAILABLE", "FN_SEND_INVALID", "FN_SEND_LIMIT", "FN_ACCESS_UNAVAILABLE", "FN_NOTIFY_INVALID", "FN_NOTIFY_UNKNOWN",
  "FN_NOTIFY_BUILT_IN", "FN_NOTIFY_LIMIT", "FN_NOTIFY_UNAVAILABLE", "FN_FETCH_INVALID", "FN_FETCH_BLOCKED", "FN_FETCH_TOO_LARGE", "FN_FETCH_FAILED",
  "FN_FETCH_LOOP", "FN_WEBSOCKETS_OFF", "FN_TIMEOUT", "FN_ERROR", "FN_HANDLER_THREW",
];

const helpOf = (name: string): IErrorHelp =>
  withText<object, IErrorHelp>({}, { plain: () => guideText(`GUIDE_ERR.${name}_PLAIN`), fix: () => guideText(`GUIDE_ERR.${name}_FIX`) });

export const GENERIC_ERROR_HELP: IErrorHelp = helpOf("GENERIC");

export const ERROR_HELP: Readonly<Record<string, IErrorHelp>> = Object.fromEntries(ERROR_CODES.map((code) => [code, helpOf(code)]));

export const errorHelp = (code: string | null | undefined): IErrorHelp => (code ? ERROR_HELP[code] : undefined) ?? GENERIC_ERROR_HELP;
