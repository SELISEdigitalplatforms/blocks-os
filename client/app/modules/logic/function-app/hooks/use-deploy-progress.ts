import { useEffect, useRef, useState } from "react";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import type { IDeployRecord } from "@/modules/logic/function-app/types/function-app.types";
import { readSse } from "@/modules/logic/functions/utils/sse";
import { deployOutcome } from "@/modules/logic/function-app/utils/deploy-steps";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";

/** How often the record is read when the event stream is not available (proxy, network, a reload of the service). */
export const DEPLOY_POLL_MS = 2_000;

const parseRecord = (data: string): IDeployRecord | null => {
  try {
    const value = JSON.parse(data) as IDeployRecord;
    return value && typeof value === "object" && typeof value.status === "string" ? value : null;
  } catch {
    return null;
  }
};

const isOver = (record: IDeployRecord | null) => deployOutcome(record) !== "running";

/**
 * Follows one deploy: the service's `stage` events (each one the whole record), and when the stream fails or ends
 * early, the record every 2 s until the deploy is over. Leaving the screen stops the watching, not the deploy.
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
      try {
        const body = await functionAppService.openStream(functionAppService.deployEventsPath(deployId), abort.signal);
        setIsStreaming(true);
        for await (const event of readSse(body)) {
          if (event.event === "stage") accept(parseRecord(event.data));
          if (isOver(latest.current)) break;
        }
      } catch {
        // Falls back to polling below.
      } finally {
        setIsStreaming(false);
      }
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
