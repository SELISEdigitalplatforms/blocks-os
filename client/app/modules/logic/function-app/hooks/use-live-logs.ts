import { useCallback, useEffect, useRef, useState } from "react";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import type { ILiveLogLine } from "@/modules/logic/function-app/types/function-app.types";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { readSse } from "@/modules/logic/functions/utils/sse";

export const MAX_LIVE_LOG_LINES = 500;
export const RECONNECT_MIN_MS = 1_000;
export const RECONNECT_MAX_MS = 10_000;

export type LiveLogsStatus = "off" | "connecting" | "live" | "reconnecting" | "stopped";

/** Answers that will not change by asking again: no sign-in, no permission, no such stream, too many streams. */
export const FINAL_STREAM_STATUSES: ReadonlySet<number> = new Set([401, 403, 404, 429]);

type RawLine = Omit<ILiveLogLine, "id">;

const parseJson = (data: string): unknown => {
  try {
    return JSON.parse(data);
  } catch {
    return null;
  }
};

const parseLine = (data: string): RawLine | null => {
  const value = parseJson(data) as Partial<RawLine> | null;
  return value && typeof value.message === "string" && typeof value.at === "string" ? (value as RawLine) : null;
};

const droppedOf = (data: string): number => {
  const lines = (parseJson(data) as { lines?: unknown } | null)?.lines;
  return typeof lines === "number" && lines > 0 ? lines : 0;
};

/** Waits, and ends early when the signal aborts. */
const pause = (ms: number, signal: AbortSignal) =>
  new Promise<void>((resolve) => {
    const timer = setTimeout(resolve, ms);
    signal.addEventListener(
      "abort",
      () => {
        clearTimeout(timer);
        resolve();
      },
      { once: true },
    );
  });

/**
 * The live log lines of one function. The stream is open only while `enabled` (someone is watching); it keeps the last
 * 500 lines, opens again 1 s to 10 s after it ends (the service ends it after a few minutes), and closes when
 * disabled or unmounted. `dropped` counts lines a slow viewer missed. Nothing is stored. A 401, 403, 404 or 429 answer
 * stops it for good (`status: "stopped"`, `stoppedBy` = the HTTP status): asking again would not help and 429 would
 * only get worse. Turning it off and on again tries once more.
 */
export const useLiveLogs = (functionId: string, enabled: boolean) => {
  const [lines, setLines] = useState<ILiveLogLine[]>([]);
  const [dropped, setDropped] = useState(0);
  const [status, setStatus] = useState<LiveLogsStatus>("off");
  const [stoppedBy, setStoppedBy] = useState<number | null>(null);
  const nextId = useRef(0);

  useEffect(() => {
    if (!enabled || !functionId) return undefined;
    const abort = new AbortController();
    let wait = RECONNECT_MIN_MS;

    const handle = (name: string, data: string) => {
      if (name === "ready") {
        wait = RECONNECT_MIN_MS;
        setStatus("live");
      } else if (name === "dropped") {
        setDropped((count) => count + droppedOf(data));
      } else if (name === "log") {
        const line = parseLine(data);
        if (!line) return;
        const id = nextId.current;
        nextId.current = id + 1;
        setLines((current) => [...current, { ...line, id }].slice(-MAX_LIVE_LOG_LINES));
      }
    };

    const run = async () => {
      setStoppedBy(null);
      while (!abort.signal.aborted) {
        setStatus((current) => (current === "live" ? "reconnecting" : "connecting"));
        try {
          const body = await functionAppService.openFunctionLogs(functionId, abort.signal);
          for await (const event of readSse(body)) handle(event.event, event.data);
        } catch (error) {
          const refused = errorInfo(error).status;
          if (refused !== null && FINAL_STREAM_STATUSES.has(refused)) {
            if (!abort.signal.aborted) {
              setStoppedBy(refused);
              setStatus("stopped");
            }
            return;
          }
        }
        if (abort.signal.aborted) return;
        setStatus("reconnecting");
        await pause(wait, abort.signal);
        wait = Math.min(wait * 2, RECONNECT_MAX_MS);
      }
    };

    run().catch(() => undefined);
    return () => abort.abort();
  }, [functionId, enabled]);

  const clear = useCallback(() => {
    setLines([]);
    setDropped(0);
  }, []);

  return { lines, dropped, status: enabled ? status : "off", stoppedBy: enabled ? stoppedBy : null, clear };
};
