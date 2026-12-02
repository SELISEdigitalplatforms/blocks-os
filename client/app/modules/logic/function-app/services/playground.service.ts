import { api } from "@/lib/http-client";
import { FUNCTION_APP_ENDPOINTS as E, FUNCTION_CALL_PREFIX } from "@/modules/logic/function-app/constants/function-app.constant";
import type {
  IPlaygroundRunAnswer,
  ISavedExample,
  ISavedFolder,
  ISavedRequest,
  ISavedRequestInput,
  ISavedRequests,
} from "@/modules/logic/function-app/types/playground.types";
import type { ICallSpec } from "@/modules/logic/function-app/utils/playground/build-call";
import { withTenantKey } from "@/modules/logic/function-app/utils/tenant-key";

/** What came back from one Playground call. */
export interface IPlaygroundAnswer {
  status: number;
  statusText: string;
  durationMs: number;
  bytes: number;
  body: string;
  headers: Record<string, string>;
  requestId: string | null;
  /** The service woke the project for this call (`x-fn-cold-start: true`). */
  coldStart: boolean;
  /** The answer came as a stream (Server-Sent Events or a chunked text stream). */
  streamed: boolean;
}

/** The call never got an answer (network, timeout, stopped): nothing ran. */
export class PlaygroundCallFailed extends Error {
  constructor(readonly reason: "network" | "timeout" | "stopped") {
    super(reason);
    this.name = "PlaygroundCallFailed";
  }
}

const sameOrigin = () => {
  const origin = globalThis.location?.origin;
  return origin && origin !== "null" ? origin : "";
};

const isStream = (type: string | null) => !!type && (type.includes("text/event-stream") || type.includes("application/x-ndjson"));

const headersOf = (response: Response) => {
  const headers: Record<string, string> = {};
  response.headers.forEach((value, name) => {
    headers[name] = value;
  });
  return headers;
};

/** Reads a streamed answer chunk by chunk, telling the caller the text so far. */
const readStream = async (response: Response, onChunk: (text: string) => void) => {
  const reader = response.body?.getReader();
  if (!reader) return response.text();
  const decoder = new TextDecoder();
  let text = "";
  for (;;) {
    const { done, value } = await reader.read();
    if (done) break;
    text += decoder.decode(value, { stream: true });
    onChunk(text);
  }
  return text + decoder.decode();
};

const failureOf = (error: unknown, timedOut: boolean, stopSignal?: AbortSignal) => {
  if (timedOut) return new PlaygroundCallFailed("timeout");
  if (stopSignal?.aborted) return new PlaygroundCallFailed("stopped");
  return error instanceof DOMException && error.name === "AbortError" ? new PlaygroundCallFailed("stopped") : new PlaygroundCallFailed("network");
};

export class PlaygroundService {
  private readonly http = api.logic;

  /**
   * One real call through the Gateway on the console's own host (`/api/fn` + `x-blocks-key`). Cookies go only in
   * "Signed in as me" mode (`spec.withCookies`). Every HTTP answer is a result (errors included); only "no answer"
   * throws {@link PlaygroundCallFailed}.
   */
  send = async (spec: ICallSpec, tenantKey: string, options: { signal?: AbortSignal; onChunk?: (text: string) => void } = {}): Promise<IPlaygroundAnswer> => {
    if (!tenantKey) throw new PlaygroundCallFailed("network");
    const timeout = new AbortController();
    let timedOut = false;
    const timer = setTimeout(() => {
      timedOut = true;
      timeout.abort();
    }, spec.timeoutMs);
    options.signal?.addEventListener("abort", () => timeout.abort(), { once: true });
    const signal = timeout.signal;
    const started = performance.now();
    try {
      const response = await fetch(`${sameOrigin()}${FUNCTION_CALL_PREFIX}${spec.path}`, {
        method: spec.method,
        headers: withTenantKey(spec.headers, tenantKey),
        body: spec.body,
        redirect: spec.followRedirects ? "follow" : "manual",
        credentials: spec.withCookies ? "include" : "omit",
        signal,
      });
      const streamed = isStream(response.headers.get("content-type"));
      const body = streamed && options.onChunk ? await readStream(response, options.onChunk) : await response.text();
      return {
        status: response.status,
        statusText: response.statusText,
        durationMs: Math.round(performance.now() - started),
        bytes: new TextEncoder().encode(body).length,
        body,
        headers: headersOf(response),
        requestId: response.headers.get("x-request-id"),
        coldStart: response.headers.get("x-fn-cold-start") === "true",
        streamed,
      };
    } catch (error) {
      throw failureOf(error, timedOut, options.signal);
    } finally {
      clearTimeout(timer);
    }
  };

  // Saved requests (shared with the team)
  getSaved = (): Promise<ISavedRequests> => this.http.get(E.PLAYGROUND_SAVED);

  createFolder = (name: string): Promise<ISavedFolder> => this.http.post(`${E.PLAYGROUND_SAVED}/folders`, { name });

  renameFolder = (folderId: string, name: string, expectedVersion: number): Promise<ISavedFolder> =>
    this.http.put(`${E.PLAYGROUND_SAVED}/folders/${encodeURIComponent(folderId)}`, { name, expectedVersion });

  deleteFolder = (folderId: string, expectedVersion: number): Promise<void> =>
    this.http.delete(`${E.PLAYGROUND_SAVED}/folders/${encodeURIComponent(folderId)}?expectedVersion=${expectedVersion}`);

  createRequest = (input: ISavedRequestInput): Promise<ISavedRequest> => this.http.post(`${E.PLAYGROUND_SAVED}/requests`, input);

  updateRequest = (requestId: string, input: ISavedRequestInput, expectedVersion: number): Promise<ISavedRequest> =>
    this.http.put(`${E.PLAYGROUND_SAVED}/requests/${encodeURIComponent(requestId)}`, { ...input, expectedVersion });

  deleteRequest = (requestId: string, expectedVersion: number): Promise<void> =>
    this.http.delete(`${E.PLAYGROUND_SAVED}/requests/${encodeURIComponent(requestId)}?expectedVersion=${expectedVersion}`);

  addExample = (requestId: string, example: ISavedExample, expectedVersion: number): Promise<ISavedRequest> =>
    this.http.post(`${E.PLAYGROUND_SAVED}/requests/${encodeURIComponent(requestId)}/examples`, { example, expectedVersion });

  // Runs without HTTP: through the project's inbox, to one function only
  sendAction = (functionId: string, action: string, payload: string): Promise<IPlaygroundRunAnswer> =>
    this.http.post(E.PLAYGROUND_ACTION, { functionId, action, payload });

  runSchedule = (functionId: string, index: number): Promise<IPlaygroundRunAnswer> => this.http.post(E.PLAYGROUND_SCHEDULE, { functionId, index });
}

export const playgroundService = new PlaygroundService();
