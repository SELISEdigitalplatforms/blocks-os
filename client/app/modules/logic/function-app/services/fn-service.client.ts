import { tStatic, useProjectStore } from "@seliseblocks/genesis-os";
import { api, getRuntimeEnv } from "@/lib/http-client";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { TENANT_KEY_NAME } from "@/modules/logic/function-app/utils/tenant-key";
import type { IActiveDeploy } from "@/modules/logic/function-app/types/function-app.types";

/**
 * The blocks-functions user API, called straight from the console (OS BE never calls it):
 * `<BLOCKS_FUNCTIONS_BASE_URL or this origin>/api/fn/manage/...`, like every other console call: `x-blocks-key` =
 * the root key and the console's own sign-in (the session cookie holding the impersonation token of the selected
 * project; the console never holds the token in script). The service takes the project from that token.
 */
export const FN_SERVICE_PREFIX = "/api/fn";

/** Codes the service answers that have a clear text for the user (`FN_SERVICE.<code>`). */
const KNOWN_CODES = new Set([
  "FN_UNAUTHORIZED",
  "FN_FORBIDDEN",
  "FN_RATE_LIMITED",
  "FN_TOO_MANY_STREAMS",
  "FN_PROJECT_NOT_READY",
  "FN_ACCESS_UNAVAILABLE",
  "FN_COMMIT_INCOMPLETE",
  "FN_TENANT_BUSY",
  "FN_NO_PREVIOUS_VERSION",
]);

const translate = (key: string) => tStatic(FUNCTION_APP_MODULE, `FN_SERVICE.${key}`);

/** Extra parts of a refusal: the deploy that blocks a new one (409), and when to try again (429, seconds). */
export interface IFnErrorExtras {
  activeDeploy?: IActiveDeploy;
  retryAfterSeconds?: number;
}

/** A refused or failed call, shaped like the console's `HttpError` (`status` + `errors`) so `errorInfo` reads it. */
export class FnServiceError extends Error {
  readonly status: number;
  readonly errors: { code: string | null; message: string; fix?: string };
  readonly activeDeploy?: IActiveDeploy;
  readonly retryAfterSeconds?: number;

  constructor(status: number, code: string | null, message: string, fix?: string, extras: IFnErrorExtras = {}) {
    super(message);
    this.name = "FnServiceError";
    this.status = status;
    this.errors = { code, message, ...(fix ? { fix } : {}) };
    this.activeDeploy = extras.activeDeploy;
    this.retryAfterSeconds = extras.retryAfterSeconds;
  }
}

const isActiveDeploy = (value: unknown): value is IActiveDeploy =>
  typeof value === "object" && value !== null && typeof (value as { deployId?: unknown }).deployId === "string";

const retryAfterOf = (response: Response): number | undefined => {
  const seconds = Number(response.headers.get("retry-after"));
  return Number.isFinite(seconds) && seconds > 0 ? seconds : undefined;
};

const sameOrigin = () => {
  const origin = globalThis.location?.origin;
  return origin && origin !== "null" ? origin : "";
};

/** The selected project (tenant id); empty when none is selected. */
export const currentTenant = (): string => useProjectStore.getState().selectedProject?.tenantId ?? "";

/** Base URL of the selected project's routes. Throws when no project is selected. */
export const tenantBase = (tenantId = currentTenant()): string => {
  if (!tenantId) throw new FnServiceError(0, null, translate("NO_PROJECT"));
  let host = getRuntimeEnv("BLOCKS_FUNCTIONS_BASE_URL") || sameOrigin();
  while (host.endsWith("/")) host = host.slice(0, -1);
  return `${host}${FN_SERVICE_PREFIX}/manage`;
};

/** The error of a non-2xx answer: a known code gets the console's text, anything else the service's message. */
export const errorOf = async (response: Response): Promise<FnServiceError> => {
  let body: { code?: unknown; message?: unknown; fix?: unknown; activeDeploy?: unknown } = {};
  try {
    body = (await response.json()) as typeof body;
  } catch {
    // Not JSON (a proxy page): the status alone.
  }
  const code = typeof body.code === "string" ? body.code : null;
  const serverText = typeof body.message === "string" && body.message ? body.message : null;
  const message = code && KNOWN_CODES.has(code) ? translate(code) : (serverText ?? translate("FAILED"));
  const extras: IFnErrorExtras = { retryAfterSeconds: retryAfterOf(response), ...(isActiveDeploy(body.activeDeploy) ? { activeDeploy: body.activeDeploy } : {}) };
  return new FnServiceError(response.status, code, message, typeof body.fix === "string" ? body.fix : undefined, extras);
};

/** Renews the console session (same lock and refresh the console's own client uses). */
const refreshSession = () => api.logic.withSessionLock(() => api.logic.refreshWithinSessionLock());

interface IFnFetchOptions {
  method?: string;
  body?: unknown;
  headers?: Record<string, string>;
  signal?: AbortSignal;
}

/**
 * One call with the root key and the session (the project comes from the impersonation token). A 401 renews the session once and asks again (the console's
 * token may just have expired); a second 401 is the caller's error. No answer at all is a status 0 error.
 */
export const fnFetch = async (path: string, options: IFnFetchOptions = {}): Promise<Response> => {
  const url = `${tenantBase()}${path}`;
  const rootKey = getRuntimeEnv("BLOCKS_X_BLOCKS_KEY") || "";
  const send = () =>
    fetch(url, {
      method: options.method ?? "GET",
      headers: {
        [TENANT_KEY_NAME]: rootKey,
        ...(options.body === undefined ? {} : { "Content-Type": "application/json" }),
        ...options.headers,
      },
      body: options.body === undefined ? undefined : JSON.stringify(options.body),
      credentials: "include",
      signal: options.signal,
    });

  let response: Response;
  try {
    response = await send();
    if (response.status === 401) {
      await refreshSession().catch(() => undefined);
      response = await send();
    }
  } catch (error) {
    if (options.signal?.aborted) throw error;
    throw new FnServiceError(0, null, translate("UNREACHABLE"));
  }
  if (!response.ok) throw await errorOf(response);
  return response;
};

/** A JSON call; 202/204 or an empty body answer null. */
export const fnRequest = async <T>(path: string, options: IFnFetchOptions = {}): Promise<T> => {
  const response = await fnFetch(path, options);
  if (response.status === 204) return null as T;
  const text = await response.text();
  return (text.trim() ? JSON.parse(text) : null) as T;
};

/** Opens a Server-Sent Events stream (fetch + reader: EventSource cannot send the project key). */
export const fnOpenStream = async (path: string, signal: AbortSignal, lastEventId?: string | null): Promise<ReadableStream<Uint8Array>> => {
  const response = await fnFetch(path, {
    headers: { Accept: "text/event-stream", ...(lastEventId ? { "Last-Event-ID": lastEventId } : {}) },
    signal,
  });
  if (!response.body) throw new FnServiceError(response.status, null, translate("FAILED"));
  return response.body;
};
