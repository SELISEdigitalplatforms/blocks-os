import { useEffect, useRef } from "react";
import { GitBranch } from "lucide-react";
import {
  registerCommand,
  registerEditorKind,
  registerPanelTab,
  registerStatusItem,
  registerView,
  WORKBENCH_COMMANDS,
} from "@/modules/logic/function-app/components/workbench/extensions";
import { flushDrafts } from "@/modules/logic/function-app/components/workbench/state/status-store";
import { DeployDialogHost } from "@/modules/logic/function-app/components/deploy-dialog/deploy-dialog";
import { DeployWatcher } from "@/modules/logic/function-app/components/deploy-dialog/deploy-watcher";
import { useDeployDialog } from "@/modules/logic/function-app/components/deploy-dialog/deploy-store";
import { DeployStatusItem } from "@/modules/logic/function-app/components/deploy-dialog/deploy-status-item";
import { useDeploys } from "@/modules/logic/function-app/hooks/use-deploys";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { changeCount } from "@/modules/logic/function-app/utils/workspace";
import { DiffEditorTab, diffTabTitle } from "@/modules/logic/function-app/components/scm/diff-editor-tab";
import { FileTimeline } from "@/modules/logic/function-app/components/scm/file-timeline";
import { MergeEditorTab, mergeTabTitle } from "@/modules/logic/function-app/components/scm/merge-editor-tab";
import { DRAFT } from "@/modules/logic/function-app/components/scm/scm.types";
import { openDiff, SCM_IDS, showFileHistory, showVersions } from "@/modules/logic/function-app/components/scm/scm-open";
import { SourceControlView } from "@/modules/logic/function-app/components/scm/source-control-view";

/** Changed files on the Source Control icon. */
const SourceControlBadge = () => {
  const { data: workspace } = useWorkspace();
  const count = changeCount(workspace);
  return count > 0 ? <span className="wb-act-badge">{count}</span> : null;
};

const isText = (value: unknown): value is string => typeof value === "string" && value.length > 0;

/**
 * Registers Source Control: the `scm` view, the TIMELINE panel tab, the `diff` and `merge` editor kinds and the
 * commands (deploy, show file history, open diff, compare with live, show versions). Returns the remover.
 */
export const registerSourceControl = (deps: { deploy: () => void; liveCommitId: () => string | null }) => {
  const removers = [
    registerView({ id: SCM_IDS.VIEW, order: 30, titleKey: "WORKBENCH.VIEW_SOURCE_CONTROL", icon: GitBranch, component: SourceControlView, badge: SourceControlBadge }),
    registerPanelTab({ id: SCM_IDS.TIMELINE, order: 40, titleKey: "WORKBENCH.PANEL_TIMELINE", component: FileTimeline }),
    registerEditorKind({ id: SCM_IDS.DIFF, title: diffTabTitle, component: DiffEditorTab }),
    registerEditorKind({ id: SCM_IDS.MERGE, title: mergeTabTitle, component: MergeEditorTab }),
    registerStatusItem({ id: "deploy", side: "left", order: 5, component: DeployStatusItem }),
    registerCommand(WORKBENCH_COMMANDS.DEPLOY, deps.deploy),
    registerCommand(SCM_IDS.SHOW_FILE_HISTORY, (path) => {
      if (isText(path)) showFileHistory(path);
    }),
    registerCommand(SCM_IDS.OPEN_DIFF, (path, from, to) => {
      if (isText(path)) openDiff({ path, from: isText(from) ? from : null, to: isText(to) ? to : DRAFT });
    }),
    registerCommand(SCM_IDS.COMPARE_WITH_LIVE, (path) => {
      if (isText(path)) openDiff({ path, from: deps.liveCommitId(), to: DRAFT });
    }),
    registerCommand(SCM_IDS.SHOW_VERSIONS, (commitId) => showVersions(isText(commitId) ? commitId : null)),
  ];
  return () => removers.forEach((remove) => remove());
};

/**
 * Mount once next to the workbench: registers Source Control and renders the deploy dialog. Deploy saves open drafts
 * first, then follows a running deploy or opens the review.
 */
export const SourceControlHost = () => {
  const { data: deploys } = useDeploys(1);
  const { data: settings } = useFunctionAppSettings();
  const open = useDeployDialog((state) => state.open);
  const latest = useRef({ running: null as string | null, live: null as string | null });
  const running = deploys?.items.find((item) => item.status === "queued" || item.status === "running");

  useEffect(() => {
    latest.current = { running: running?.deployId ?? null, live: settings?.deployedCommitId ?? null };
  });

  useEffect(
    () =>
      registerSourceControl({
        deploy: () => {
          const runningId = latest.current.running;
          if (runningId) {
            open({ deployId: runningId });
            return;
          }
          flushDrafts()
            .then(() => open())
            .catch(() => open());
        },
        liveCommitId: () => latest.current.live,
      }),
    [open],
  );

  return (
    <>
      <DeployDialogHost />
      <DeployWatcher />
    </>
  );
};
