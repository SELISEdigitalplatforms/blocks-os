import { useCallback, useEffect, useRef, useState } from "react";
import { appLogService } from "@/modules/logic/function-app/services/app-log.service";
import type { IAppLogFilter, IAppLogLine, IAppLogQuery } from "@/modules/logic/function-app/types/app-log.types";
import { DAY_MS, HOUR_MS, matchesFilter, mergeLines, parseLiveLine, serviceLinesOf, MAX_APP_LOG_ROWS } from "@/modules/logic/function-app/utils/app-log";
import { functionBeService } from "@/modules/logic/function-app/services/function-be.service";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { FINAL_STREAM_STATUSES, RECONNECT_MAX_MS, RECONNECT_MIN_MS } from "@/modules/logic/function-app/hooks/use-live-logs";
import { readSse } from "@/modules/logic/functions/utils/sse";

export type AppLogStatus = "off" | "connecting" | "live" | "reconnecting" | "stopped";

/** Lines read from the history in one request. */
export const HISTORY_PAGE = 500;

/** How often the service's own events (pod events, deploys, pause) are read while the view is open. */
export const SERVICE_EVENTS_POLL_MS = 10_000;
const SERVICE_EVENTS_PAGE = 50;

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

const droppedOf = (data: string): number => {
  try {
    const lines = (JSON.parse(data) as { lines?: unknown } | null)?.lines;
    return typeof lines === "number" && lines > 0 ? lines : 0;
  } catch {
    return 0;
  }
};

/** Time range of the history the view has read so far; older reads go before `from`. */
interface IWindow {
  from: number;
  to: number;
  /** Cursor of the next older page inside the range; undefined when the range is read to its end. */
  cursor?: string;
  /** True when nothing older can exist (the service keeps 24 hours). */
  done: boolean;
}

const iso = (time: number) => new Date(time).toISOString();

/**
 * The app log of the Functions app for the logs panel: the last hour from the history when it opens, then live lines
 * of the stream appended. `loadOlder` reads further back (up to 24 hours). While `paused` new lines wait and are added
 * on resume. `clear` empties the view only (nothing is deleted). The stream opens again after it ends and fills the
 * gap from the history; a 401, 403, 404 or 429 answer stops it for good. The list keeps at most 2,000 rows.
 */
export const useAppLog = (filter: IAppLogFilter, enabled = true) => {
  const [lines, setLines] = useState<IAppLogLine[]>([]);
  const [loading, setLoading] = useState(false);
  const [historyError, setHistoryError] = useState(false);
  const [canLoadOlder, setCanLoadOlder] = useState(false);
  const [loadingOlder, setLoadingOlder] = useState(false);
  const [status, setStatus] = useState<AppLogStatus>("off");
  const [stoppedBy, setStoppedBy] = useState<number | null>(null);
  const [dropped, setDropped] = useState(0);
  const [paused, setPaused] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const [held, setHeld] = useState(0);
  const pausedRef = useRef(false);
  const waiting = useRef<IAppLogLine[]>([]);
  const clearedAt = useRef("");
  const windowRef = useRef<IWindow | null>(null);
  const filterRef = useRef(filter);
  const lastAt = useRef(0);

  const { functionId, level, kind, q } = filter;

  // Read by the effects and the stream handler without making them run again.
  useEffect(() => {
    filterRef.current = filter;
  });

  const apply = useCallback((incoming: readonly IAppLogLine[]) => {
    const fresh = incoming.filter((line) => line.at > clearedAt.current);
    if (fresh.length === 0) return;
    lastAt.current = Math.max(lastAt.current, ...fresh.map((line) => new Date(line.at).getTime()));
    if (pausedRef.current) {
      waiting.current = mergeLines(waiting.current, fresh, MAX_APP_LOG_ROWS);
      setHeld(waiting.current.length);
    } else setLines((current) => mergeLines(current, fresh));
  }, []);

  // History: the last hour, again whenever a filter changes.
  useEffect(() => {
    if (!enabled) return undefined;
    let current = true;
    const to = Date.now();
    const from = to - HOUR_MS;
    windowRef.current = null;
    waiting.current = [];
    lastAt.current = 0;
    /* eslint-disable react-hooks/set-state-in-effect -- a new filter starts a new read: the view is emptied first */
    setHeld(0);
    setLines([]);
    setCanLoadOlder(false);
    setHistoryError(false);
    setLoading(true);
    /* eslint-enable react-hooks/set-state-in-effect */
    const wanted: IAppLogQuery = { ...filterRef.current, from: iso(from), to: iso(to), limit: HISTORY_PAGE };
    appLogService
      .getLogs(wanted)
      .then((page) => {
        if (!current) return;
        windowRef.current = { from, to, ...(page.next ? { cursor: page.next } : {}), done: false };
        setCanLoadOlder(true);
        apply(page.lines);
      })
      .catch(() => current && setHistoryError(true))
      .finally(() => current && setLoading(false));
    return () => {
      current = false;
    };
    // `kind` and `q` are read through the ref when the effect runs; they are listed so a change reads again.
  }, [enabled, functionId, level, kind, q, attempt, apply]);

  const loadOlder = useCallback(async () => {
    const range = windowRef.current;
    if (!range || range.done) return;
    setLoadingOlder(true);
    try {
      const dayStart = Date.now() - DAY_MS;
      let next: IWindow;
      let page;
      if (range.cursor) {
        page = await appLogService.getLogs({ ...filterRef.current, from: iso(range.from), to: iso(range.to), before: range.cursor, limit: HISTORY_PAGE });
        next = { from: range.from, to: range.to, ...(page.next ? { cursor: page.next } : {}), done: false };
      } else {
        const to = range.from;
        const from = Math.max(dayStart, to - HOUR_MS * 23);
        page = await appLogService.getLogs({ ...filterRef.current, from: iso(from), to: iso(to), limit: HISTORY_PAGE });
        next = { from, to, ...(page.next ? { cursor: page.next } : {}), done: false };
      }
      next.done = next.cursor === undefined && next.from <= dayStart + 1_000;
      windowRef.current = next;
      setCanLoadOlder(!next.done);
      setLines((current) => mergeLines(current, page.lines));
    } catch {
      setHistoryError(true);
    } finally {
      setLoadingOlder(false);
    }
  }, []);

  // Service events: pod events and the service audit, read again every 10 s, shown as app lines in the same range.
  useEffect(() => {
    if (!enabled) return undefined;
    let current = true;
    const read = () => {
      Promise.allSettled([functionBeService.getPodEvents(0, SERVICE_EVENTS_PAGE), functionBeService.getAudit(0, SERVICE_EVENTS_PAGE)])
        .then(([pods, audit]) => {
          if (!current) return;
          const since = iso(windowRef.current?.from ?? Date.now() - HOUR_MS);
          const lines = serviceLinesOf(pods.status === "fulfilled" ? pods.value.items : [], audit.status === "fulfilled" ? audit.value.items : [], since);
          apply(lines.filter((line) => matchesFilter(line, filterRef.current)));
        })
        .catch(() => undefined);
    };
    read();
    const timer = setInterval(read, SERVICE_EVENTS_POLL_MS);
    return () => {
      current = false;
      clearInterval(timer);
    };
  }, [enabled, functionId, level, kind, q, attempt, apply]);

  // Live: the stream of the whole app, kept open while enabled.
  useEffect(() => {
    if (!enabled) return undefined;
    const abort = new AbortController();
    let wait = RECONNECT_MIN_MS;
    let connected = false;

    const fillGap = () => {
      const since = lastAt.current > 0 ? lastAt.current - 1_000 : Date.now() - 5 * 60_000;
      const to = Date.now();
      appLogService
        .getLogs({ ...filterRef.current, from: iso(Math.max(since, to - DAY_MS + 1_000)), to: iso(to + 1_000), limit: HISTORY_PAGE })
        .then((page) => apply(page.lines))
        .catch(() => undefined);
    };

    const handle = (name: string, data: string) => {
      if (name === "ready") {
        wait = RECONNECT_MIN_MS;
        setStatus("live");
        if (connected) fillGap();
        connected = true;
      } else if (name === "dropped") {
        setDropped((count) => count + droppedOf(data));
      } else if (name === "log") {
        const line = parseLiveLine(data);
        if (line && matchesFilter(line, filterRef.current)) apply([line]);
      }
    };

    const run = async () => {
      setStoppedBy(null);
      while (!abort.signal.aborted) {
        setStatus((now) => (now === "live" ? "reconnecting" : "connecting"));
        try {
          const body = await appLogService.openLogStream({ functionId, level }, abort.signal);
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
  }, [enabled, functionId, level, apply]);

  const pauseTo = useCallback((value: boolean) => {
    pausedRef.current = value;
    setPaused(value);
    if (!value && waiting.current.length > 0) {
      const queued = waiting.current;
      waiting.current = [];
      setHeld(0);
      setLines((current) => mergeLines(current, queued));
    }
  }, []);

  /** Empties the view only; lines older than now do not come back from a later read. */
  const clear = useCallback(() => {
    clearedAt.current = iso(Date.now());
    waiting.current = [];
    setHeld(0);
    setLines([]);
    setDropped(0);
  }, []);

  const retry = useCallback(() => setAttempt((count) => count + 1), []);

  return {
    lines,
    loading,
    historyError,
    status: enabled ? status : ("off" as AppLogStatus),
    stoppedBy,
    dropped,
    paused,
    pauseTo,
    clear,
    loadOlder,
    canLoadOlder,
    loadingOlder,
    retry,
    held,
  };
};
