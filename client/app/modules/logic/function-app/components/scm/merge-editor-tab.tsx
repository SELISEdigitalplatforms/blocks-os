import { tStatic } from "@seliseblocks/genesis-os";
import { useQueryClient } from "@tanstack/react-query";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import type { IEditorTabProps } from "@/modules/logic/function-app/components/workbench/extensions";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import type { IEditorTab } from "@/modules/logic/function-app/components/workbench/state/tab-model";
import { WORKSPACE_QUERY_KEY } from "@/modules/logic/function-app/hooks/use-workspace";
import type { IWorkingCopy } from "@/modules/logic/function-app/types/function-app.types";
import { MergeEditor } from "@/modules/logic/function-app/components/scm/merge-editor";
import { splitPath } from "@/modules/logic/function-app/components/scm/scm-logic";
import { openMerge } from "@/modules/logic/function-app/components/scm/scm-open";

/** Tab title: "pricing.ts (Merging)". */
export const mergeTabTitle = (tab: IEditorTab) => tStatic(FUNCTION_APP_MODULE, "SCM.TAB_MERGE", { name: splitPath(tab.target).name });

/** The merge editor as a workbench tab; after a file is done, the next file with conflicts opens. */
export const MergeEditorTab = ({ tab, groupIndex }: Readonly<IEditorTabProps>) => {
  const queryClient = useQueryClient();
  const close = () => useEditorStore.getState().close(groupIndex, tab.id);
  const done = () => {
    close();
    const copy = queryClient.getQueryData<IWorkingCopy>(WORKSPACE_QUERY_KEY);
    const next = copy?.conflicts.find((path) => path !== tab.target);
    if (next) openMerge(next);
  };
  return <MergeEditor key={tab.target} path={tab.target} onDone={done} onCancel={close} />;
};
