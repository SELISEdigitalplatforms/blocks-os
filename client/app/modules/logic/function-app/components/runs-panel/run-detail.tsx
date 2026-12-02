import { Code2, Play, RotateCcw } from "lucide-react";
import { useQueryClient } from "@tanstack/react-query";
import { useNavigate } from "react-router";
import { useScopedPath, useT } from "@seliseblocks/genesis-os";
import { showErrorToast, showInfoToast } from "@/hooks/use-toast";
import { RunLogLines, StatusPill } from "@/modules/logic/function-app/components/runs-panel/run-parts";
import { locationSource, plainSentence, triggerName, type IRunRow } from "@/modules/logic/function-app/components/runs-panel/run-model";
import { playgroundCallOf } from "@/modules/logic/function-app/components/runs-panel/playground-replays";
import { revealInFile } from "@/modules/logic/function-app/components/problems/reveal";
import { FUNCTION_APP_MODULE, FUNCTION_APP_QUERY_KEY, FUNCTION_APP_ROUTES } from "@/modules/logic/function-app/constants/function-app.constant";
import { useFunctionCall, useRunTail } from "@/modules/logic/function-app/hooks/use-function-call";
import { useRun } from "@/modules/logic/function-app/hooks/use-monitor";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { parseErrorLocation } from "@/modules/logic/function-app/utils/code-scan";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { functionPathIn, presentFiles } from "@/modules/logic/function-app/utils/workspace";
import { formatAbsoluteTime, formatDuration, formatRelativeTime } from "@/modules/logic/functions/utils/format";

const TITLE_KEY = { succeeded: "RUNS_PANEL.TITLE_OK", failed: "RUNS_PANEL.TITLE_FAILED", running: "RUNS_PANEL.TITLE_RUNNING" } as const;

/** The log lines of a run: the live tail while it runs, the stored lines afterwards. */
const useRunLines = (row: IRunRow) => {
  const stored = useRun(row.status === "running" ? null : row.requestId);
  const tail = useRunTail(row.status === "running" ? row.requestId : null, null);
  return row.status === "running" ? (tail.data?.lines ?? []) : (stored.data?.logs ?? []);
};

/** "Run again": sends the Playground call of this run once more from the browser. */
const useRunAgain = (row: IRunRow) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const queryClient = useQueryClient();
  const call = useFunctionCall();
  const saved = playgroundCallOf(row.requestId);
  const run = () => {
    if (!saved) return;
    call.mutate(saved.input, {
      onSuccess: (result) => {
        showInfoToast({ description: t("RUNS_PANEL.RERUN_DONE", { status: result.status }) });
        queryClient.invalidateQueries({ queryKey: [FUNCTION_APP_QUERY_KEY, "monitor"] }).catch(() => undefined);
      },
      onError: (error) => showErrorToast({ errors: errorInfo(error).message ?? t("RUNS_PANEL.RERUN_FAILED") }),
    });
  };
  return { available: saved !== null, run, isPending: call.isPending };
};

/** What one run did, in plain words, with the ways to act on it. */
export const RunDetail = ({ row }: Readonly<{ row: IRunRow }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const { data: workspace } = useWorkspace();
  const lines = useRunLines(row);
  const again = useRunAgain(row);

  const paths = presentFiles(workspace).map((file) => file.path);
  const place = parseErrorLocation(locationSource(lines).join("\n"), paths);
  const functionPath = functionPathIn(workspace, row.functionId);
  const target = place ?? (paths.includes(functionPath) ? { path: functionPath, line: 1, column: 1 } : null);
  const playground = `${scoped(FUNCTION_APP_ROUTES.PLAYGROUND)}?functionId=${encodeURIComponent(row.functionId)}&runId=${encodeURIComponent(row.requestId)}`;
  const time = formatRelativeTime(row.endedAt);

  return (
    <div>
      <div className="wbx-title">
        <StatusPill status={row.status} />
        <span title={formatAbsoluteTime(row.endedAt)}>{t(TITLE_KEY[row.status], { time })}</span>
      </div>
      {row.status === "failed" && <p style={{ margin: "6px 0 2px" }}>{plainSentence(row.errorCode, lines)}</p>}
      <p className="wbx-muted wbx-small" style={{ margin: "2px 0 0" }}>
        {t("RUNS_PANEL.TOOK", { time: formatDuration(row.durationMs) })} · {triggerName(row.trigger)} · {row.functionId}
        {row.errorCode && (
          <>
            {" · "}
            <span>{t("RUNS_PANEL.CODE")}</span> <code className="wbx-mono">{row.errorCode}</code>
          </>
        )}
      </p>
      <div className="wbx-actions">
        {target && (
          <button type="button" className="wbx-btn wbx-btn-primary" onClick={() => revealInFile(target.path, target.line, target.column ?? 1)}>
            <Code2 className="h-3.5 w-3.5" />
            <span>{t("RUNS_PANEL.SHOW_IN_CODE")}</span>
          </button>
        )}
        {again.available && (
          <button type="button" className="wbx-btn" disabled={again.isPending} onClick={again.run}>
            <RotateCcw className="h-3.5 w-3.5" />
            <span>{t("RUNS_PANEL.RUN_AGAIN")}</span>
          </button>
        )}
        <button type="button" className="wbx-btn" onClick={() => navigate(playground)}>
          <Play className="h-3.5 w-3.5" />
          <span>{t("RUNS_PANEL.OPEN_IN_PLAYGROUND")}</span>
        </button>
      </div>
      <details className="wbx-details" open={row.status === "failed"}>
        <summary>{t("RUNS_PANEL.DETAILS")}</summary>
        <RunLogLines lines={lines} emptyText={t("RUNS_PANEL.NO_LINES")} />
      </details>
    </div>
  );
};
