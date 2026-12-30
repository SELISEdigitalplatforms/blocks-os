import { openEditor, runCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import { encodeDiffTarget, type IDiffTarget } from "@/modules/logic/function-app/components/scm/scm-logic";
import { useScmStore } from "@/modules/logic/function-app/components/scm/scm-store";

/** Editor kinds and ids this feature registers. */
export const SCM_IDS = {
  VIEW: "scm",
  TIMELINE: "timeline",
  DIFF: "diff",
  MERGE: "merge",
  SHOW_FILE_HISTORY: "scm.showFileHistory",
  OPEN_DIFF: "scm.openDiff",
  COMPARE_WITH_LIVE: "scm.compareWithLive",
  SHOW_VERSIONS: "scm.showVersions",
} as const;

export const openDiff = (target: IDiffTarget) => openEditor(SCM_IDS.DIFF, encodeDiffTarget(target));

export const openMerge = (path: string) => openEditor(SCM_IDS.MERGE, path);

/** Shows the Versions list (Source Control view), optionally with one version open. */
export const showVersions = (commitId?: string | null) => {
  if (commitId) useScmStore.getState().selectVersion(commitId);
  runCommand(WORKBENCH_COMMANDS.SHOW_VIEW, SCM_IDS.VIEW);
};

/** The File history of one file: the Changes view with its File history section open on that file. */
export const showFileHistory = (path: string) => {
  const scm = useScmStore.getState();
  scm.setTimelinePath(path);
  scm.setHistoryOpen(true);
  runCommand(WORKBENCH_COMMANDS.SHOW_VIEW, SCM_IDS.VIEW);
};
