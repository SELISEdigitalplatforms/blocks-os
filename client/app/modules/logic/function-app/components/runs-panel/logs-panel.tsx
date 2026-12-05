import { useT } from "@seliseblocks/genesis-os";
import { RunLogLines } from "@/modules/logic/function-app/components/runs-panel/run-parts";
import { errorsOf, linesOf, triggerName } from "@/modules/logic/function-app/components/runs-panel/run-model";
import "@/modules/logic/function-app/components/runs-panel/features.css";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useFailedRunDetails, useRuns } from "@/modules/logic/function-app/hooks/use-monitor";
import { formatRelativeTime } from "@/modules/logic/functions/utils/format";

const FAILED_RUNS = 10;

/** One failed run: when, which function, and the errors and lines the history stored for it. */
const FailedRunLogs = ({
  requestId,
  functionId,
  trigger,
  at,
  rows,
}: Readonly<{ requestId: string; functionId: string; trigger: string; at: string; rows: Parameters<typeof linesOf>[0] }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const errors = errorsOf(rows);
  return (
    <div className="wbx-detail" data-request-id={requestId}>
      <p className="wbx-muted wbx-small" style={{ margin: "6px 0 2px" }}>
        {formatRelativeTime(at)} · {functionId} · {triggerName(trigger)}
      </p>
      {errors.map((error) => (
        <p key={`${error.code}-${error.op ?? ""}-${error.message}`} className="wbx-small" style={{ margin: "2px 0" }}>
          <code className="wbx-mono">{error.code}</code> {error.message}
        </p>
      ))}
      <RunLogLines lines={linesOf(rows)} emptyText={t("RUNS_PANEL.NO_LINES")} />
    </div>
  );
};

/** LOGS tab: the lines the run history kept. Lines are stored only for runs that failed, so this shows the latest failed runs. */
export const LogsPanel = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const failed = useRuns({ status: "error" }, FAILED_RUNS);
  const runs = failed.data?.runs ?? [];
  const details = useFailedRunDetails(runs.map((run) => run.requestId));

  const body = () => {
    if (failed.isLoading) return <p className="wbx-empty">{t("RUNS_PANEL.LOADING")}</p>;
    if (failed.isError) return <p className="wbx-empty">{t("RUNS_PANEL.LOAD_FAILED")}</p>;
    if (runs.length === 0) return <p className="wbx-empty">{t("RUNS_PANEL.LOGS_EMPTY")}</p>;
    return runs.map((run, index) => {
      const rows = details[index]?.data?.rows;
      return rows ? (
        <FailedRunLogs key={run.requestId} requestId={run.requestId} functionId={run.functionId} trigger={run.trigger} at={run.at} rows={rows} />
      ) : (
        <p key={run.requestId} className="wbx-empty">
          {details[index]?.isError ? t("RUNS_PANEL.DETAIL_FAILED") : t("RUNS_PANEL.LOADING")}
        </p>
      );
    });
  };

  return (
    <div className="wbx-side" style={{ height: "100%" }}>
      <p className="wbx-muted wbx-small" style={{ margin: "6px 8px" }}>
        {t("RUNS_PANEL.LOGS_ONLY_FAILED")}
      </p>
      <div className="wbx-scroll">{body()}</div>
    </div>
  );
};
