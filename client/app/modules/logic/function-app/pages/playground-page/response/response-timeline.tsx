import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { LogLines } from "@/modules/logic/function-app/pages/playground-page/response/log-lines";
import { formatMs } from "@/modules/logic/function-app/pages/playground-page/parts/common";
import type { IRunLogLine, IRunRecord } from "@/modules/logic/function-app/types/function-app.types";

export interface ITimelineRow {
  key: string;
  label: string;
  ms: number;
  tone: "wake" | "platform" | "code";
}

/**
 * Where the time went, from what is recorded: the time the browser waited, and the run record's duration (middleware and
 * the function together). The rest is the trip, the checks and, after a quiet period, waking up.
 */
export const timelineRows = (clientMs: number | null, run: IRunRecord | null, coldStart: boolean, names: { wake: string; platform: string; code: string }): ITimelineRow[] => {
  const rows: ITimelineRow[] = [];
  const codeMs = run?.durationMs ?? null;
  if (clientMs !== null && codeMs !== null && clientMs > codeMs) {
    rows.push({ key: "platform", label: coldStart ? names.wake : names.platform, ms: clientMs - codeMs, tone: coldStart ? "wake" : "platform" });
  }
  if (codeMs !== null) rows.push({ key: "code", label: names.code, ms: codeMs, tone: "code" });
  return rows;
};

const TONE_CLASS: Record<ITimelineRow["tone"], string> = {
  wake: "bg-violet-400",
  platform: "bg-slate-400",
  code: "bg-green-500",
};

interface IResponseTimelineProps {
  clientMs: number | null;
  run: IRunRecord | null;
  coldStart: boolean;
  functionId: string | null;
  lines: IRunLogLine[];
}

/** Bars for the wait parts, then this run's log lines. Step-by-step times are shown once the run record has them. */
export const ResponseTimeline = ({ clientMs, run, coldStart, functionId, lines }: Readonly<IResponseTimelineProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const rows = timelineRows(clientMs, run, coldStart, {
    wake: t("PG.TL_WAKE"),
    platform: t("PG.TL_PLATFORM"),
    code: t("PG.TL_CODE", { name: functionId ?? "" }),
  });
  const total = Math.max(1, ...rows.map((row) => row.ms));
  return (
    <div className="flex flex-col gap-3">
      <div className="flex items-center justify-between">
        <span className="text-sm font-semibold">{t("PG.WHERE_TIME_WENT")}</span>
        {coldStart && <span className="text-xs text-medium-emphasis">{t("PG.TL_MOSTLY_WAKE")}</span>}
      </div>
      {rows.length === 0 && <p className="text-xs text-medium-emphasis">{t("PG.TL_WAITING")}</p>}
      <ul className="flex flex-col gap-2" aria-label={t("PG.WHERE_TIME_WENT")}>
        {rows.map((row) => (
          <li key={row.key} className="grid grid-cols-[180px_minmax(0,1fr)_64px] items-center gap-3 text-xs">
            <span>{row.label}</span>
            <span className="h-2 rounded-full bg-muted">
              <span className={`block h-2 rounded-full ${TONE_CLASS[row.tone]}`} style={{ width: `${Math.max(2, (row.ms / total) * 100)}%` }} />
            </span>
            <span className="text-right">{formatMs(row.ms)}</span>
          </li>
        ))}
      </ul>
      {rows.length > 0 && <p className="text-xs text-low-emphasis">{t("PG.TL_STEPS_NOTE")}</p>}
      <div className="rounded-md border">
        <div className="border-b px-3 py-2 text-xs font-semibold">{t("PG.LOG_LINES_OF_RUN")}</div>
        <LogLines lines={lines} emptyText={t("PG.NO_LOGS_YET")} />
      </div>
    </div>
  );
};
