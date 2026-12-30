import { useEffect, useState } from "react";
import { parseAsString, useQueryState } from "nuqs";
import { useT } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { EmptyWorkspace } from "@/modules/logic/function-app/components/empty-workspace/empty-workspace";
import { FunctionsHeader } from "@/modules/logic/function-app/components/functions-header/functions-header";
import { LoadError } from "@/modules/logic/function-app/components/os-pages/load-error";
import { SourceControlHost } from "@/modules/logic/function-app/components/scm/source-control-host";
import { TransferHost } from "@/modules/logic/function-app/components/project-transfer/transfer-host";
import { showLogs } from "@/modules/logic/function-app/components/app-log/app-log-request";
import { openEvents } from "@/modules/logic/function-app/components/events/events-store";
import { useRunsUi } from "@/modules/logic/function-app/components/runs-panel/runs-store";
import { openTool, registerCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import { NewFunctionDialog } from "@/modules/logic/function-app/components/new-function-dialog/new-function-dialog";
import { LoadProgress, WorkbenchSkeleton } from "@/modules/logic/function-app/components/workbench/parts/workbench-skeleton";
import { TOOL_TABS } from "@/modules/logic/function-app/components/workbench/state/tab-model";
import { Workbench } from "@/modules/logic/function-app/components/workbench/workbench";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { useEditorChunkStatus } from "@/modules/logic/function-app/utils/editor-chunk";
import { LIMITS_QUERY_VALUE, openLimitsPage } from "@/modules/logic/function-app/utils/limits";
import { loadProgressOf } from "@/modules/logic/function-app/utils/load-progress";
import { functionFile, functionIds, middlewareNames } from "@/modules/logic/function-app/utils/workspace";

/**
 * The Functions page: OS page header (status, Dashboard · More (Playground, History, Import, Export) · Deploy) and the workbench filling the
 * rest. With no functions or middleware yet it shows the "create your first function" state instead. `?file=<path>`
 * opens that file, `?runId=<id>` shows that run in the Runs tab, `?panel=logs|events` (with `eventStatus=failed`) opens the Logs or Events tab (the name of the old bottom panel stays in links), `?settings=limits` opens Limits & plan (older links to the list, middleware or packages pages land here too).
 * Until the file list and the editor chunk have arrived (both load at the same time) a skeleton of the workbench and a
 * progress bar stand in; an error or an empty workspace never waits for the editor.
 */
export const FunctionsPage = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: workspace, isError, refetch } = useWorkspace();
  const [fileParam] = useQueryState("file", parseAsString);
  const [runParam] = useQueryState("runId", parseAsString);
  const [panelParam] = useQueryState("panel", parseAsString);
  const [eventStatusParam] = useQueryState("eventStatus", parseAsString);
  const [settingsParam, setSettingsParam] = useQueryState("settings", parseAsString);
  const [created, setCreated] = useState<string | null>(null);
  const [isNewOpen, setIsNewOpen] = useState(false);
  useEffect(() => registerCommand(WORKBENCH_COMMANDS.NEW_FUNCTION, () => setIsNewOpen(true)), []);
  const isEmpty = !!workspace && functionIds(workspace).length === 0 && middlewareNames(workspace).length === 0;
  const progress = loadProgressOf(!!workspace, useEditorChunkStatus());
  const isLoading = progress.step !== "ready";
  const showsWorkbench = !isError && !isEmpty && !isLoading;

  // `?runId=` (e.g. "Open run" in the Playground or the dashboard) shows that run in the Runs tab.
  useEffect(() => {
    if (!runParam || !showsWorkbench) return;
    useRunsUi.getState().select(runParam);
    openTool(TOOL_TABS.RUNS);
  }, [runParam, showsWorkbench]);

  // `?panel=logs` (the dashboard's "Open logs") opens the Logs tab; `?panel=events&eventStatus=failed` (the dashboard's
  // failed-events note and alert) opens the Events tab with that filter.
  useEffect(() => {
    if (!showsWorkbench) return;
    if (panelParam === "logs") showLogs("");
    if (panelParam === "events") openEvents(eventStatusParam === "failed" ? { filter: { status: "failed" } } : {});
  }, [panelParam, eventStatusParam, showsWorkbench]);

  // `?settings=limits` (the dashboard's storage banner, the deploy list) opens Settings › Limits & plan.
  useEffect(() => {
    if (settingsParam !== LIMITS_QUERY_VALUE || !showsWorkbench) return;
    openLimitsPage();
    setSettingsParam(null).catch(() => undefined);
  }, [settingsParam, setSettingsParam, showsWorkbench]);

  const body = () => {
    if (isError) return <LoadError className="flex-1" title={t("LIST.ERROR_TITLE")} description={t("LIST.ERROR_TEXT")} onRetry={() => refetch()} />;
    if (isEmpty) return <EmptyWorkspace />;
    if (isLoading) return <WorkbenchSkeleton className="flex-1" />;
    return <Workbench className="flex-1" initialFile={created ?? fileParam} />;
  };

  return (
    <section className="flex h-[calc(100dvh-60px)] min-h-[560px] flex-col p-4">
      <FunctionsHeader />
      <div className="relative flex min-h-0 flex-1 flex-col">
        {!isError && !isEmpty && <LoadProgress progress={progress} />}
        {body()}
      </div>
      <SourceControlHost />
      <TransferHost />
      <NewFunctionDialog open={isNewOpen} onOpenChange={setIsNewOpen} onCreated={(id) => setCreated(functionFile(id))} />
    </section>
  );
};
