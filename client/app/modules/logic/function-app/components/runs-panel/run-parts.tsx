import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import type { RunStatus } from "@/modules/logic/function-app/components/runs-panel/run-model";
import type { IFunctionRunLog } from "@/modules/logic/function-app/types/function-app.types";
import { formatTimeOfDay } from "@/modules/logic/functions/utils/format";

const PILL_KIND: Readonly<Record<RunStatus, string>> = { succeeded: "ok", failed: "failed" };
const PILL_KEY: Readonly<Record<RunStatus, string>> = {
  succeeded: "RUNS_PANEL.STATUS_OK",
  failed: "RUNS_PANEL.STATUS_FAILED",
};

/** "Failed" or "OK" in a colored pill. */
export const StatusPill = ({ status }: Readonly<{ status: RunStatus }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <span className="wbx-pill" data-kind={PILL_KIND[status]}>
      {t(PILL_KEY[status])}
    </span>
  );
};

const LEVEL_KEY: Readonly<Record<string, string>> = {
  info: "RUNS_PANEL.LEVEL_INFO",
  warn: "RUNS_PANEL.LEVEL_WARN",
  error: "RUNS_PANEL.LEVEL_ERROR",
};
const LEVEL_KIND: Readonly<Record<string, string>> = { info: "info", warn: "warn", error: "error" };

/** "Info", "Warning" or "Error" in a colored pill. */
export const LevelPill = ({ level }: Readonly<{ level: string }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <span className="wbx-pill" data-kind={LEVEL_KIND[level] ?? "info"}>
      {LEVEL_KEY[level] ? t(LEVEL_KEY[level]) : level}
    </span>
  );
};

/** The log lines of a run: time, then the message (errors red, warnings amber). */
export const RunLogLines = ({ lines, emptyText }: Readonly<{ lines: readonly IFunctionRunLog[]; emptyText: string }>) => {
  if (lines.length === 0) return <p className="wbx-empty">{emptyText}</p>;
  const seen = new Map<string, number>();
  const keyed = lines.map((line) => {
    const base = `${line.at}|${line.level}|${line.message}`;
    const count = seen.get(base) ?? 0;
    seen.set(base, count + 1);
    return { line, key: `${base}|${count}` };
  });
  return (
    <div className="wbx-lines">
      {keyed.map(({ line, key }) => (
        <div key={key} className="wbx-line" data-level={line.level}>
          <span className="wbx-line-time">{formatTimeOfDay(line.at)}</span>
          <span>{line.message}</span>
        </div>
      ))}
    </div>
  );
};
