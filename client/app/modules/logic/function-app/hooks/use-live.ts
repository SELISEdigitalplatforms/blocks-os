import { useEffect, useState } from "react";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import type { ITenantLive } from "@/modules/logic/function-app/types/function-app.types";
import { readSse } from "@/modules/logic/functions/utils/sse";

/** How often the live view is read when the event stream is not available. */
export const LIVE_POLL_MS = 5_000;

export type LiveMode = "connecting" | "streaming" | "polling";

const parseLive = (data: string): ITenantLive | null => {
  try {
    const value = JSON.parse(data) as ITenantLive;
    return value && typeof value.state === "string" ? value : null;
  } catch {
    return null;
  }
};

/**
 * The tenant app's live view (state, pods, last-minute traffic, backlog): the service's `live` events every 5 s, and
 * when the stream cannot be opened or ends, a read every 5 s.
 */
export const useLive = () => {
  const [live, setLive] = useState<ITenantLive | null>(null);
  const [mode, setMode] = useState<LiveMode>("connecting");
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    const abort = new AbortController();
    let timer: ReturnType<typeof setTimeout> | null = null;

    const poll = async () => {
      if (abort.signal.aborted) return;
      try {
        const value = await functionAppService.getLive();
        // An empty answer (the service has no view yet) keeps the last one on screen.
        if (value) setLive(value);
        setFailed(false);
      } catch {
        setFailed(true);
      }
      if (!abort.signal.aborted) timer = setTimeout(() => poll(), LIVE_POLL_MS);
    };

    const stream = async () => {
      try {
        const body = await functionAppService.openStream(functionAppService.liveStreamPath(), abort.signal);
        setMode("streaming");
        for await (const event of readSse(body)) {
          const value = event.event === "live" ? parseLive(event.data) : null;
          if (value) {
            setLive(value);
            setFailed(false);
          }
        }
      } catch {
        // Falls back to polling below.
      }
      if (abort.signal.aborted) return;
      setMode("polling");
      await poll();
    };

    stream().catch(() => undefined);
    return () => {
      abort.abort();
      if (timer) clearTimeout(timer);
    };
  }, []);

  return { live, mode, failed };
};
