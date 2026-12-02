import { useT } from "@seliseblocks/genesis-os";
import { StatusPill } from "@/modules/logic/function-app/components/runs-panel/run-parts";
import { toRunRows } from "@/modules/logic/function-app/components/runs-panel/run-model";
import { useRunsUi } from "@/modules/logic/function-app/components/runs-panel/runs-store";
import "@/modules/logic/function-app/components/runs-panel/features.css";
import { runCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useRunsFiltered } from "@/modules/logic/function-app/hooks/use-monitor";
import { formatRelativeTime } from "@/modules/logic/functions/utils/format";

const RUNS_TAB = "runs";
const RECENT = 30;

/** Runs side bar view: the latest calls; a click shows the run in the RUNS panel. */
export const RunsView = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const select = useRunsUi((state) => state.select);
  const { data, isLoading, isError } = useRunsFiltered({}, 0, RECENT);
  const rows = toRunRows(data?.items ?? []);

  if (isLoading) return <p className="wbx-empty">{t("RUNS_PANEL.LOADING")}</p>;
  if (isError) return <p className="wbx-empty">{t("RUNS_PANEL.LOAD_FAILED")}</p>;
  if (rows.length === 0) return <p className="wbx-empty">{t("RUNS_PANEL.EMPTY")}</p>;
  return (
    <div className="wbx-scroll">
      {rows.map((row) => (
        <button
          key={row.key}
          type="button"
          className="wbx-row"
          onClick={() => {
            select(row.requestId);
            runCommand(WORKBENCH_COMMANDS.SHOW_PANEL_TAB, RUNS_TAB);
          }}
        >
          <StatusPill status={row.status} />
          <span className="wbx-row-note" style={{ color: "var(--vs-ui)" }}>
            {row.functionId}
          </span>
          <span className="wbx-row-duration" style={{ width: "auto" }}>
            {formatRelativeTime(row.endedAt)}
          </span>
        </button>
      ))}
    </div>
  );
};
