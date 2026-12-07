import { useEffect, useRef, useState } from "react";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import type { IDeployRecord } from "@/modules/logic/function-app/types/function-app.types";
import { readSse } from "@/modules/logic/functions/utils/sse";
import { deployOutcome } from "@/modules/logic/function-app/utils/deploy-steps";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";

/** How often the record is read when the event stream is not available (proxy, network, a reload of the service). */
export const DEPLOY_POLL_MS = 2_000;
/** The stream is opened again this often at most (it ends after 30 min, or when a replica restarts), resuming by event id. */
export const DEPLOY_STREAM_RECONNECTS = 5;
export const DEPLOY_RECONNECT_MS = 1_000;
/** Answers that will not change by asking again: no sign-in, no permission, no such deploy, too many streams. */
const FINAL_STATUSES: ReadonlySet<number> = new Set([401, 403, 404, 429]);

const parseRecord = (data: string): IDeployRecord | null => {
  try {
    const value = JSON.parse(data) as IDeployRecord;
    return value && typeof value === "object" && typeof value.status === "string" ? value : null;
  } catch {
    return null;
  }
};

const isOver = (record: IDeployRecord | null) => deployOutcome(record) !== "running";

interface IStreamSteps {
  accept: (data: string) => void;
  isOver: () => boolean;
  setStreaming: (on: boolean) => void;
  wait: (ms: number) => Promise<void>;
}

/** One open stream: its `stage` events until it ends or the deploy is over. Answers the last event id seen. */
const readStream = async (body: ReadableStream<Uint8Array>, steps: IStreamSteps, lastEventId: string | null) => {
  let last = lastEventId;
  for await (const event of readSse(body)) {
    if (event.id) last = event.id;
    if (event.event === "stage") steps.accept(event.data);
    if (steps.isOver()) break;
  }
  return last;
};

/**
 * The deploy's event stream, opened again with `Last-Event-ID` when an open stream ends or breaks before the deploy is
 * over (up to 5 times). Returns when the deploy is over, the stream could not be opened, or it was refused for good.
 */
const followStream = async (deployId: string, signal: AbortSignal, steps: IStreamSteps) => {
  let lastEventId: string | null = null;
  for (let attempt = 0; attempt <= DEPLOY_STREAM_RECONNECTS; attempt++) {
    let opened = false;
    try {
      const body = await functionAppService.openStream(functionAppService.deployEventsPath(deployId), signal, lastEventId);
      opened = true;
      steps.setStreaming(true);
      lastEventId = await readStream(body, steps, lastEventId);
    } catch (error) {
      const status = errorInfo(error).status;
      // Not opened at all (proxy, no stream support) or refused for good: the caller reads the record instead.
      if (!opened || (status !== null && FINAL_STATUSES.has(status))) return;
    } finally {
      steps.setStreaming(false);
    }
    if (signal.aborted || steps.isOver()) return;
    await steps.wait(DEPLOY_RECONNECT_MS * (attempt + 1));
  }
};

/**
 * Follows one deploy: the service's `stage` events (each one the whole record). When an open stream ends or breaks
 * before the deploy is over it is opened again with `Last-Event-ID` (no state is sent twice), up to 5 times; when it
 * cannot be opened, the record is read every 2 s until the deploy is over. No request waits for the build. Leaving
 * the screen stops the watching, not the deploy.
 * The polling also stops when the service has no such deploy (an empty answer or 404): `isMissing` is then true.
 */
export const useDeployProgress = (deployId: string | null) => {
  // Kept with the deploy it belongs to, so a new deploy id starts from nothing without a reset in the effect.
  const [state, setState] = useState<{ deployId: string | null; record: IDeployRecord | null }>({ deployId: null, record: null });
  const record = state.deployId === deployId ? state.record : null;
  const [isStreaming, setIsStreaming] = useState(false);
  const [missingFor, setMissingFor] = useState<string | null>(null);
  const latest = useRef<IDeployRecord | null>(null);

  useEffect(() => {
    if (!deployId) return undefined;
    const abort = new AbortController();
    let timer: ReturnType<typeof setTimeout> | null = null;
    latest.current = null;

    const accept = (next: IDeployRecord | null) => {
      if (!next) return;
      latest.current = next;
      setState({ deployId, record: next });
    };

    const poll = async () => {
      if (abort.signal.aborted || isOver(latest.current)) return;
      try {
        const next = await functionAppService.getDeploy(deployId);
        if (!next && !latest.current) {
          // No such deploy: asking again would never change that.
          setMissingFor(deployId);
          return;
        }
        accept(next);
      } catch (error) {
        if (errorInfo(error).status === 404) {
          setMissingFor(deployId);
          return;
        }
        // Any other failed read is retried on the next tick; the deploy goes on regardless.
      }
      if (!abort.signal.aborted && !isOver(latest.current)) timer = setTimeout(() => poll(), DEPLOY_POLL_MS);
    };

    const stream = async () => {
      await followStream(deployId, abort.signal, {
        accept: (data) => accept(parseRecord(data)),
        isOver: () => isOver(latest.current),
        setStreaming: setIsStreaming,
        wait: (ms) =>
          new Promise<void>((resolve) => {
            timer = setTimeout(resolve, ms);
          }),
      });
      if (!abort.signal.aborted && !isOver(latest.current)) await poll();
    };

    stream().catch(() => undefined);
    return () => {
      abort.abort();
      if (timer) clearTimeout(timer);
    };
  }, [deployId]);

  return { record, outcome: deployOutcome(record), isStreaming, isMissing: missingFor === deployId && !record };
};
