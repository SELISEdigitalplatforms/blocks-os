import { useMutation, useQueryClient } from "@tanstack/react-query";
import { tStatic } from "@seliseblocks/genesis-os";
import { showErrorToast, showInfoToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { refreshWorkspace, WORKSPACE_QUERY_KEY } from "@/modules/logic/function-app/hooks/use-workspace";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import type { IWorkingCopy } from "@/modules/logic/function-app/types/function-app.types";
import type { IWorkspaceChangeOp } from "@/modules/logic/function-app/types/functions-editor.types";
import { errorInfo, isStaleVersion } from "@/modules/logic/function-app/utils/errors";

/**
 * Several file changes in one step (`POST workspace/changes`): all are written or none, with the working copy
 * version read at that moment. A stale version (changed in another tab) reloads the files and asks to try again —
 * the other change is never overwritten. Resolves true when written.
 */
export const useWorkspaceChanges = () => {
  const queryClient = useQueryClient();
  const mutation = useMutation({
    mutationFn: ({ ops, expectedVersion }: { ops: IWorkspaceChangeOp[]; expectedVersion: number }) =>
      functionAppService.applyChanges(ops, expectedVersion),
    onSuccess: (result) =>
      queryClient.setQueryData<IWorkingCopy>(WORKSPACE_QUERY_KEY, (copy) => (copy ? { ...copy, version: result.version } : copy)),
    onSettled: () => refreshWorkspace(queryClient),
  });

  const apply = async (ops: IWorkspaceChangeOp[]): Promise<boolean> => {
    const version = queryClient.getQueryData<IWorkingCopy>(WORKSPACE_QUERY_KEY)?.version;
    if (ops.length === 0 || version === undefined) return false;
    try {
      await mutation.mutateAsync({ ops, expectedVersion: version });
      return true;
    } catch (error) {
      if (isStaleVersion(error)) showInfoToast({ description: tStatic(FUNCTION_APP_MODULE, "SETTINGS_TAB.STALE") });
      else showErrorToast({ errors: errorInfo(error).message ?? tStatic(FUNCTION_APP_MODULE, "FILES.SAVE_FAILED") });
      return false;
    }
  };

  return { apply, isPending: mutation.isPending };
};
