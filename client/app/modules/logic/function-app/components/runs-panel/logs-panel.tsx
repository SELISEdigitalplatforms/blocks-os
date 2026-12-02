import { useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { LevelPill } from "@/modules/logic/function-app/components/runs-panel/run-parts";
import "@/modules/logic/function-app/components/runs-panel/features.css";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useLogs } from "@/modules/logic/function-app/hooks/use-monitor";
import type { ILogFilters } from "@/modules/logic/function-app/types/functions-editor.types";
import { formatTimeOfDay } from "@/modules/logic/functions/utils/format";

const PAGE_SIZE = 100;
type LevelFilter = "all" | "info" | "warn" | "error";
const LEVELS: readonly LevelFilter[] = ["all", "info", "warn", "error"];
const LEVEL_KEY: Readonly<Record<LevelFilter, string>> = {
  all: "RUNS_PANEL.FILTER_ALL",
  info: "RUNS_PANEL.LEVEL_INFO",
  warn: "RUNS_PANEL.LEVEL_WARN",
  error: "RUNS_PANEL.LEVEL_ERROR",
};

/** LOGS tab: what your functions wrote with ctx.log, newest first, as plain sentences with a level. */
export const LogsPanel = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [level, setLevel] = useState<LevelFilter>("all");
  const [live, setLive] = useState(false);
  const filters: ILogFilters = level === "all" ? {} : { level };
  const { data, isLoading, isError } = useLogs(filters, 0, PAGE_SIZE, { live });
  const lines = data?.items ?? [];

  const body = () => {
    if (isLoading) return <p className="wbx-empty">{t("RUNS_PANEL.LOADING")}</p>;
    if (isError) return <p className="wbx-empty">{t("RUNS_PANEL.LOGS_UNAVAILABLE")}</p>;
    if (lines.length === 0) return <p className="wbx-empty">{t("RUNS_PANEL.LOGS_EMPTY")}</p>;
    return lines.map((line) => (
      <div key={`${line.requestId}-${line.podName}-${line.seq}`} className="wbx-row" style={{ cursor: "default" }}>
        <span className="wbx-row-time" style={{ width: 96 }}>
          {formatTimeOfDay(line.at)}
        </span>
        <LevelPill level={line.level} />
        <span className="wbx-muted">{line.functionId}</span>
        <span className="wbx-row-note" style={{ color: "var(--vs-ui)" }} title={line.message}>
          {line.message}
        </span>
      </div>
    ));
  };

  return (
    <div className="wbx-side" style={{ height: "100%" }}>
      <div className="wbx-toolbar">
        {LEVELS.map((item) => (
          <button key={item} type="button" className="wbx-chip" aria-pressed={level === item} onClick={() => setLevel(item)}>
            {t(LEVEL_KEY[item])}
          </button>
        ))}
        <button type="button" className="wbx-live" aria-pressed={live} onClick={() => setLive(!live)}>
          <span className="wbx-dot" aria-hidden="true" />
          <span>{t("RUNS_PANEL.LIVE")}</span>
        </button>
      </div>
      <div className="wbx-scroll">{body()}</div>
    </div>
  );
};
