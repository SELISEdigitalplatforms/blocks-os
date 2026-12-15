import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useT } from "@seliseblocks/genesis-os";
import { showErrorToast, showInfoToast } from "@/hooks/use-toast";
import { openFile } from "@/modules/logic/function-app/components/workbench/extensions";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import type { IExample } from "@/modules/logic/function-app/constants/guide-examples";
import { refreshWorkspace, useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import { errorInfo, isStaleVersion } from "@/modules/logic/function-app/utils/errors";
import { planExample } from "@/modules/logic/function-app/utils/example-ops";
import { presentFiles } from "@/modules/logic/function-app/utils/workspace";

/**
 * "Use this example": writes the code file and its settings file in one batch with the working copy version, then
 * opens the code. A version that moved meanwhile (another tab saved) reloads the workspace and asks to try again;
 * nothing is overwritten.
 */
export const useExample = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const queryClient = useQueryClient();
  const { data: workspace } = useWorkspace();
  const mutation = useMutation({
    mutationFn: async (example: IExample) => {
      if (!workspace) throw new Error("workspace not loaded");
      const plan = planExample(example, presentFiles(workspace).map((file) => file.path));
      await functionAppService.applyChanges(plan.ops, workspace.version);
      return plan;
    },
    onSuccess: async (plan) => {
      await refreshWorkspace(queryClient);
      openFile(plan.codePath);
      showInfoToast({ description: t("GUIDE.EXAMPLE_ADDED", { path: plan.codePath }) });
    },
    onError: async (error) => {
      if (isStaleVersion(error)) {
        await refreshWorkspace(queryClient);
        showInfoToast({ description: t("GUIDE.EXAMPLE_STALE") });
        return;
      }
      showErrorToast({ errors: errorInfo(error).message ?? t("GUIDE.EXAMPLE_FAILED") });
    },
  });
  return { use: (example: IExample) => mutation.mutate(example), isPending: mutation.isPending, ready: !!workspace };
};
