import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useT } from "@seliseblocks/genesis-os";
import { showErrorToast, showInfoToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { openFile } from "@/modules/logic/function-app/components/workbench/extensions";
import {
  moveFiles,
  planDelete,
  planMove,
  type IMove,
} from "@/modules/logic/function-app/components/workbench/explorer/explorer-moves";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import {
  flushDrafts,
  useEditorStatus,
} from "@/modules/logic/function-app/components/workbench/state/status-store";
import {
  refreshWorkspace,
  useDeleteFiles,
  useSaveFiles,
  WORKSPACE_QUERY_KEY,
} from "@/modules/logic/function-app/hooks/use-workspace";
import { useIdleReady } from "@/modules/logic/function-app/hooks/use-idle-ready";
import { useWorkspaceSnapshot } from "@/modules/logic/function-app/hooks/use-workspace-snapshot";
import type { IWorkingCopy } from "@/modules/logic/function-app/types/function-app.types";
import { errorInfo, isStaleVersion } from "@/modules/logic/function-app/utils/errors";
import { newFileContents } from "@/modules/logic/function-app/utils/new-file";
import { newFunctionSettings } from "@/modules/logic/function-app/utils/new-function-settings";
import { functionIdOf } from "@/modules/logic/function-app/utils/workspace";
import { useSystemOnlyReason } from "@blocks-idp/iam/hooks/use-grant-scope";
import { parseMiddlewareSettings } from "@/modules/logic/function-app/utils/settings-files";
import { middlewareNameOfSettings } from "@/modules/logic/function-app/utils/workspace";
import { useCan } from "@/lib/feature-access/feature-access-context";

const isUnder = (path: string, target: string) =>
  target.endsWith("/") ? path.startsWith(target) : path === target;

/**
 * Create, rename/move and delete in the explorer. Open drafts are saved first, so a rename never loses typing and an
 * auto-save never writes a file back to its old path. Each action refreshes the working copy when it ends, also after
 * a failure half way (the explorer then shows what really happened).
 */
export const useExplorerActions = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const queryClient = useQueryClient();
  // The file contents are only read to order a new middleware: not needed for the first paint of the tree.
  const idle = useIdleReady();
  const { workspace, snapshot } = useWorkspaceSnapshot({ enabled: idle });
  const saveFiles = useSaveFiles();
  // A function's permission is created through the permissions' API: `permissions::manage` too (SPEC37 Appendix B).
  const canManagePermissions = useCan()("permissions", "manage");
  const canCreatePermission = useSystemOnlyReason() === undefined && canManagePermissions;
  const deleteFiles = useDeleteFiles();
  const move = useMutation({
    mutationFn: ({ moves, expectedVersion }: { moves: IMove[]; expectedVersion: number }) =>
      moveFiles(moves, expectedVersion),
    onSettled: () => refreshWorkspace(queryClient),
  });

  const fail = (error: unknown, fallbackKey: string) =>
    showErrorToast({
      errors: isStaleVersion(error)
        ? t("WORKBENCH.CHANGED_ELSEWHERE")
        : (errorInfo(error).message ?? t(fallbackKey)),
    });

  /** The working copy as cached now: a draft saved a moment ago already moved its version on. */
  const latestCopy = () => queryClient.getQueryData<IWorkingCopy>(WORKSPACE_QUERY_KEY) ?? workspace;

  const middlewareOrders = () =>
    [...snapshot.keys()]
      .filter((path) => middlewareNameOfSettings(path))
      .map((path) => parseMiddlewareSettings(snapshot.get(path)).order);

  /** Creates a file (with its settings file for a function or middleware) and opens it. */
  const create = async (path: string) => {
    if (!latestCopy()) return false;
    const functionId = functionIdOf(path);
    const made = functionId
      ? await newFunctionSettings(functionId, canCreatePermission)
      : undefined;
    const settings = made?.settings;
    const copy = latestCopy();
    if (!copy) return false;
    try {
      await saveFiles.mutateAsync({
        files: newFileContents(path, middlewareOrders(), settings),
        expectedVersion: copy.version,
      });
      if (made?.noRights) showInfoToast({ description: t("WHO_CAN_CALL.NO_RIGHTS") });
      openFile(path);
      return true;
    } catch (error) {
      fail(error, "NEW_FILE.FAILED");
      return false;
    }
  };

  /** Renames or moves a file or folder (`/` at the end); open tabs follow. */
  const rename = async (from: string, to: string) => {
    await flushDrafts();
    const copy = latestCopy();
    const moves = planMove(copy, from, to);
    if (!copy || moves.length === 0) return false;
    try {
      await move.mutateAsync({ moves, expectedVersion: copy.version });
      moves.forEach((item) => useEditorStatus.getState().forget(item.from));
      useEditorStore.getState().rename(from, to);
      return true;
    } catch (error) {
      fail(error, "WORKBENCH.RENAME_FAILED");
      return false;
    }
  };

  /** Deletes a file or folder (`/` at the end) and closes its tabs. */
  const remove = async (path: string) => {
    await flushDrafts();
    const copy = latestCopy();
    const paths = planDelete(copy, path);
    if (!copy || paths.length === 0) return false;
    try {
      await deleteFiles.mutateAsync({ paths, expectedVersion: copy.version });
      paths.forEach((item) => useEditorStatus.getState().forget(item));
      useEditorStore.getState().closeWhere((tab) => isUnder(tab.target, path));
      return true;
    } catch (error) {
      fail(error, "WORKBENCH.DELETE_FAILED");
      return false;
    }
  };

  return {
    workspace,
    create,
    rename,
    remove,
    isBusy: saveFiles.isPending || deleteFiles.isPending || move.isPending,
  };
};
