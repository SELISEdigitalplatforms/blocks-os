import { fnOpenStream, fnRequest } from "@/modules/logic/function-app/services/fn-service.client";
import type { IAppLogPage, IAppLogQuery } from "@/modules/logic/function-app/types/app-log.types";

const query = (params: Record<string, string | number | undefined>) => {
  const search = new URLSearchParams();
  Object.entries(params).forEach(([key, value]) => {
    if (value !== undefined && value !== "") search.set(key, String(value));
  });
  const text = search.toString();
  return text ? `?${text}` : "";
};

/** The app log of the Function BE: history (24 h) and the live stream of every function. */
export const appLogService = {
  /** History, newest first; `before` is the `next` of the previous page. */
  getLogs: (filters: IAppLogQuery): Promise<IAppLogPage> => fnRequest(`/logs${query({ ...filters })}`),

  /** Live lines of the whole app (SSE); the service ends the stream after a few minutes, the caller opens it again. */
  openLogStream: (filters: Pick<IAppLogQuery, "functionId" | "level">, signal: AbortSignal): Promise<ReadableStream<Uint8Array>> =>
    fnOpenStream(`/logs/stream${query({ ...filters })}`, signal),
};
