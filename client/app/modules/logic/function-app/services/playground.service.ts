import { api } from "@/lib/http-client";
import { FUNCTION_APP_ENDPOINTS as E, FUNCTION_CALL_PREFIX } from "@/modules/logic/function-app/constants/function-app.constant";
import type {
  IPlaygroundRunAnswer,
  ISavedFolder,
  ISavedRequest,
  ISavedRequestInput,
  ISavedRequests,
} from "@/modules/logic/function-app/types/playground.types";
import type { ICallSpec } from "@/modules/logic/function-app/utils/playground/build-call";
import { fnRequest } from "@/modules/logic/function-app/services/fn-service.client";
import { withTenantKey } from "@/modules/logic/function-app/utils/tenant-key";
import { answerHeaders } from "@/modules/logic/function-app/utils/answer-headers";

/** blocks-functions Playground routes (under `/api/fn/manage`): they put one item in the project's inbox. */
const PLAYGROUND_ACTION = "/playground/action";
const PLAYGROUND_SCHEDULE = "/playground/schedule";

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
  constructor(readonly reason: "network" | "stopped") {
    super(reason);
    this.name = "PlaygroundCallFailed";
  }
}

const sameOrigin = () => {
  const origin = globalThis.location?.origin;
  return origin && origin !== "null" ? origin : "";
};

const isStream = (type: string | null) => !!type && (type.includes("text/event-stream") || type.includes("application/x-ndjson"));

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

const failureOf = (error: unknown, stopSignal?: AbortSignal) => {
  if (stopSignal?.aborted) return new PlaygroundCallFailed("stopped");
  return error instanceof DOMException && error.name === "AbortError" ? new PlaygroundCallFailed("stopped") : new PlaygroundCallFailed("network");
};

export class PlaygroundService {
  private readonly http = api.logic;

  /**
   * One real call through the Gateway on the console's own host (`/api/fn` + `x-blocks-key`). No cookies are ever sent
   * (`credentials: "omit"`): functions take only `Authorization: Bearer`. Every HTTP answer is a result (errors included); only "no answer"
   * throws {@link PlaygroundCallFailed}.
   */
  send = async (spec: ICallSpec, tenantKey: string, options: { signal?: AbortSignal; onChunk?: (text: string) => void } = {}): Promise<IPlaygroundAnswer> => {
    if (!tenantKey) throw new PlaygroundCallFailed("network");
    // No time limit: the call waits for the answer until Stop.
    const signal = options.signal;
    const started = performance.now();
    try {
      const response = await fetch(`${sameOrigin()}${FUNCTION_CALL_PREFIX}${spec.path}`, {
        method: spec.method,
        headers: withTenantKey(spec.headers, tenantKey),
        body: spec.body,
        redirect: spec.followRedirects ? "follow" : "manual",
        credentials: "omit",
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
        headers: answerHeaders(response),
        requestId: response.headers.get("x-request-id"),
        coldStart: response.headers.get("x-fn-cold-start") === "true",
        streamed,
      };
    } catch (error) {
      throw failureOf(error, options.signal);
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

  // Runs without HTTP: through the project's inbox, to one function only (blocks-functions routes, manage right)
  sendAction = (functionId: string, action: string, payload: string): Promise<IPlaygroundRunAnswer> =>
    fnRequest(PLAYGROUND_ACTION, { method: "POST", body: { functionId, action, payload } });

  runSchedule = (functionId: string, index: number): Promise<IPlaygroundRunAnswer> =>
    fnRequest(PLAYGROUND_SCHEDULE, { method: "POST", body: { functionId, index } });
}

export const playgroundService = new PlaygroundService();
