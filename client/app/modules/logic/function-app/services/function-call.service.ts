import { FUNCTION_CALL_PREFIX } from "@/modules/logic/function-app/constants/function-app.constant";
import { withTenantKey } from "@/modules/logic/function-app/utils/tenant-key";

/** One call of a deployed function, as the Playground and the Test panel show it. */
export interface IFunctionCallRequest {
  method: string;
  /** Path after `/api/fn`, with its query string. */
  path: string;
  tenantKey: string;
  body?: string;
  headers?: Record<string, string>;
  signal?: AbortSignal;
}

export interface IFunctionCallResult {
  status: number;
  statusText: string;
  durationMs: number;
  bytes: number;
  body: string;
  headers: Record<string, string>;
  requestId: string | null;
}

const sameOrigin = () => {
  const origin = globalThis.location?.origin;
  return origin && origin !== "null" ? origin : "";
};

/** Calls of deployed functions through the cluster Gateway (plain fetch, not the OS or Function BE API). */
export class FunctionCallService {
  /**
   * Calls a deployed function through the cluster Gateway on the console's own host (`/api/fn` + `x-blocks-key` =
   * the tenant). Every answer is a result, errors included: the screen shows the status the caller would get.
   */
  callFunction = async (request: IFunctionCallRequest): Promise<IFunctionCallResult> => {
    const headers = withTenantKey(request.headers ?? {}, request.tenantKey);
    const hasBody = request.body !== undefined && request.body !== "" && !["GET", "HEAD"].includes(request.method);
    if (hasBody && !Object.keys(headers).some((name) => name.toLowerCase() === "content-type")) {
      headers["Content-Type"] = "application/json";
    }
    const started = performance.now();
    const response = await fetch(`${sameOrigin()}${FUNCTION_CALL_PREFIX}${request.path}`, {
      method: request.method,
      headers,
      body: hasBody ? request.body : undefined,
      signal: request.signal,
    });
    const body = await response.text();
    const answerHeaders: Record<string, string> = {};
    response.headers.forEach((value, name) => {
      answerHeaders[name] = value;
    });
    return {
      status: response.status,
      statusText: response.statusText,
      durationMs: Math.round(performance.now() - started),
      bytes: new TextEncoder().encode(body).length,
      body,
      headers: answerHeaders,
      requestId: response.headers.get("x-request-id"),
    };
  };
}

export const functionCallService = new FunctionCallService();
