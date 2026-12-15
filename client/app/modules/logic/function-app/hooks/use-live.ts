import { useEffect, useState } from "react";
import { functionBeService } from "@/modules/logic/function-app/services/function-be.service";
import type { ITenantLive } from "@/modules/logic/function-app/types/function-app.types";
import { readSse } from "@/modules/logic/lib/sse";

/** How often the live view is read while the event stream is not open. */
export const LIVE_POLL_MS = 5_000;

/** The service sends a live event every 5 s; no event for this long means the stream hangs, so it is opened again. */
export const LIVE_STALL_MS = 20_000;

/** Waits before the stream is opened again after it ended or failed (the service ends each stream after 30 min). */
export const LIVE_RECONNECT_MS = [2_000, 5_000, 15_000, 30_000, 60_000] as const;

export type LiveMode = "connecting" | "streaming" | "polling";

const parseLive = (data: string): ITenantLive | null => {
  try {
    const value = JSON.parse(data) as ITenantLive;
    return value && typeof value.state === "string" ? value : null;
  } catch {
    return null;
  }
};

const pageHidden = () => typeof document !== "undefined" && document.visibilityState === "hidden";

/**
 * The tenant app's live view (state, pods, last-minute traffic, backlog): the service's `live` events every 5 s. When the
 * stream cannot be opened, ends (the service closes it after 30 min) or hangs, the view is read every 5 s and the stream is
 * opened again (2 s, 5 s, … up to 60 s apart). Reads are skipped while the browser tab is hidden.
 */
export const useLive = () => {
  const [live, setLive] = useState<ITenantLive | null>(null);
  const [mode, setMode] = useState<LiveMode>("connecting");
  const [failed, setFailed] = useState(false);
  const [updatedAt, setUpdatedAt] = useState<number | null>(null);

  useEffect(() => {
    const stop = new AbortController();
    let streaming = false;
    let attempt = 0;
    let pollTimer: ReturnType<typeof setTimeout> | null = null;
    let reconnectTimer: ReturnType<typeof setTimeout> | null = null;

    const accept = (value: ITenantLive) => {
      setLive(value);
      setUpdatedAt(Date.now());
      setFailed(false);
    };

    const poll = async () => {
      pollTimer = null;
      if (stop.signal.aborted || streaming) return;
      if (!pageHidden()) {
        try {
          const value = await functionBeService.getLive();
          // An empty answer (the service has no view yet) keeps the last one on screen.
          if (value) accept(value);
          else setFailed(false);
        } catch {
          setFailed(true);
        }
      }
      if (!stop.signal.aborted && !streaming && pollTimer === null) pollTimer = setTimeout(() => poll().catch(() => undefined), LIVE_POLL_MS);
    };

    const connect = async () => {
      reconnectTimer = null;
      const current = new AbortController();
      const abortCurrent = () => current.abort();
      stop.signal.addEventListener("abort", abortCurrent);
      let stall: ReturnType<typeof setTimeout> | null = null;
      const armStall = () => {
        if (stall) clearTimeout(stall);
        stall = setTimeout(abortCurrent, LIVE_STALL_MS);
      };
      try {
        armStall();
        const body = await functionBeService.openStream(functionBeService.liveStreamPath(), current.signal);
        streaming = true;
        attempt = 0;
        setMode("streaming");
        for await (const event of readSse(body)) {
          armStall();
          const value = event.event === "live" ? parseLive(event.data) : null;
          if (value) accept(value);
        }
      } catch {
        // Read every 5 s below until the stream is open again.
      } finally {
        if (stall) clearTimeout(stall);
        stop.signal.removeEventListener("abort", abortCurrent);
        streaming = false;
      }
      if (stop.signal.aborted) return;
      setMode("polling");
      if (pollTimer === null) poll().catch(() => undefined);
      const wait = LIVE_RECONNECT_MS[Math.min(attempt, LIVE_RECONNECT_MS.length - 1)];
      attempt += 1;
      reconnectTimer = setTimeout(() => connect().catch(() => undefined), wait);
    };

    connect().catch(() => undefined);
    return () => {
      stop.abort();
      if (pollTimer) clearTimeout(pollTimer);
      if (reconnectTimer) clearTimeout(reconnectTimer);
    };
  }, []);

  return { live, mode, failed, updatedAt };
};
