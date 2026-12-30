import { useEffect, useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { Loader2, RotateCcw, Square, XCircle } from "lucide-react";
import { Button } from "@/components/ui-kits/button/button";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import type { IRunState } from "@/modules/logic/function-app/hooks/use-playground-runner";

/** The code and message of a refusal body (`{ code, message }`), if it has one. */
export const refusalOf = (body: string): { code: string | null; message: string | null } => {
  try {
    const parsed = JSON.parse(body) as { code?: unknown; message?: unknown; error?: { code?: unknown; message?: unknown } };
    const source = parsed.error ?? parsed;
    return { code: typeof source.code === "string" ? source.code : null, message: typeof source.message === "string" ? source.message : null };
  } catch {
    return { code: null, message: null };
  }
};

/** 401 / 403 in plain words, with the next step. */
export const AccessExplain = ({ status, body, signedIn, onAddToken }: Readonly<{ status: number; body: string; signedIn: boolean; onAddToken: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (status !== 401 && status !== 403) return null;
  const { code, message } = refusalOf(body);
  const noKey = code === "FN_NO_KEY";
  let key = "PG.EXPLAIN_403";
  if (status === 401 && noKey) key = "PG.EXPLAIN_401_KEY";
  else if (status === 401) key = signedIn ? "PG.EXPLAIN_401_TOKEN" : "PG.EXPLAIN_401";
  const text = t(key);
  return (
    <div className="flex flex-col gap-2 rounded-md border border-warning-300 bg-warning-50 p-3 text-sm dark:bg-transparent">
      <div className="flex items-center gap-2">
        <span className="rounded-sm bg-red-100 px-1.5 text-xs font-semibold text-red-800">{status}</span>
        <span className="font-semibold">{t(status === 401 ? "PG.NOT_SIGNED_IN" : "PG.NOT_ALLOWED")}</span>
      </div>
      <p>{text}</p>
      {message && <p className="text-xs text-medium-emphasis">{message}</p>}
      {status === 401 && !noKey && (
        <div>
          <Button size="sm" variant="outline" onClick={onAddToken}>
            {t("PG.ADD_TOKEN")}
          </Button>
        </div>
      )}
    </div>
  );
};

/** The functions are waking up: seconds since the first "waking" answer, and why the call waits. */
const WakingState = ({ since, onStop }: Readonly<{ since: number; onStop: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [nowMs, setNowMs] = useState(() => Date.now());
  useEffect(() => {
    const timer = setInterval(() => setNowMs(Date.now()), 1000);
    return () => clearInterval(timer);
  }, []);
  return (
    <output className="flex flex-col gap-1">
      <div className="flex items-center gap-2 text-sm text-medium-emphasis">
        <Loader2 className="h-4 w-4 animate-spin" aria-hidden="true" />
        <span>{t("PG.WAKING", { seconds: Math.max(0, Math.floor((nowMs - since) / 1000)) })}</span>
        <Button size="sm" variant="outline" className="ml-auto h-7 gap-1 text-xs" onClick={onStop}>
          <Square className="h-3 w-3" aria-hidden="true" />
          <span>{t("PG.STOP")}</span>
        </Button>
      </div>
      <p className="text-xs text-medium-emphasis">{t("PG.WAKING_NOTE")}</p>
    </output>
  );
};

/** Waiting for the answer (or the stream so far), with Stop. */
export const SendingState = ({ run, onStop }: Readonly<{ run: IRunState; onStop: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (run.wakingSince !== undefined) return <WakingState since={run.wakingSince} onStop={onStop} />;
  return (
    <div className="flex flex-col gap-2">
      <div className="flex items-center gap-2 text-sm text-medium-emphasis">
        <Loader2 className="h-4 w-4 animate-spin" aria-hidden="true" />
        <span>{run.streamText === undefined ? t("PG.WAITING") : t("PG.STREAMING")}</span>
        {run.request.kind === "http" && (
          <Button size="sm" variant="outline" className="ml-auto h-7 gap-1 text-xs" onClick={onStop}>
            <Square className="h-3 w-3" aria-hidden="true" />
            <span>{t("PG.STOP")}</span>
          </Button>
        )}
      </div>
      {run.streamText !== undefined && (
        <pre className="max-h-72 overflow-auto rounded-md border p-2 font-mono text-xs" aria-label={t("PG.STREAMING")}>
          {run.streamText}
        </pre>
      )}
    </div>
  );
};

const FAILURE_KEY: Record<NonNullable<IRunState["failure"]>["reason"], string> = {
  network: "PG.FAILED_NETWORK",
  stopped: "PG.FAILED_STOPPED",
  refused: "PG.FAILED_REFUSED",
  wake_timeout: "PG.FAILED_WAKE_TIMEOUT",
};

/** Nothing came back (network, stopped, wake time over) or the run was refused. */
export const FailedState = ({ run, onRetry }: Readonly<{ run: IRunState; onRetry: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const reason = run.failure?.reason ?? "network";
  return (
    <div className="flex flex-col gap-2 rounded-md border p-4 text-sm">
      <div className="flex items-center gap-2 font-semibold">
        <XCircle className="h-4 w-4 text-error" aria-hidden="true" />
        <span>{t("PG.CALL_FAILED")}</span>
      </div>
      <p>{t(FAILURE_KEY[reason])}</p>
      {run.failure?.message && <p className="text-xs text-medium-emphasis">{run.failure.message}</p>}
      {reason !== "refused" && reason !== "wake_timeout" && <p className="text-xs text-medium-emphasis">{t("PG.NOTHING_RAN")}</p>}
      <div>
        <Button size="sm" variant="outline" className="gap-1.5" onClick={onRetry}>
          <RotateCcw className="h-3.5 w-3.5" aria-hidden="true" />
          <span>{t("PG.TRY_AGAIN")}</span>
        </Button>
      </div>
    </div>
  );
};
