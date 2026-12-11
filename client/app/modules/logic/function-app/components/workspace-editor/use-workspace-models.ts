import { useEffect, useMemo, useRef } from "react";
import type { Monaco } from "@monaco-editor/react";
import { useQueryClient } from "@tanstack/react-query";
import { tStatic } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { showErrorToast } from "@/hooks/use-toast";
import {
  acquireWorkspaceModels,
  type IModelFile,
  type IWorkspaceModelIo,
  type IWorkspaceModelsHandle,
} from "@/modules/logic/function-app/components/workspace-editor/workspace-models";
import {
  fetchWorkspaceFileText,
  useSaveFile,
  useWorkspace,
  WORKSPACE_QUERY_KEY,
} from "@/modules/logic/function-app/hooks/use-workspace";
import type { IWorkingCopy } from "@/modules/logic/function-app/types/function-app.types";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";

/**
 * Keeps one Monaco model per project file while a code editor is open (see workspace-models). The text of a file nobody
 * has open comes from the same cache as the editors; a change made to it (a rename across files) is saved with the
 * working copy's current version, through the same save every edit uses, so it shows in Source Control as a change.
 */
export const useWorkspaceModels = (monaco: Monaco | null) => {
  const queryClient = useQueryClient();
  const { data: workspace } = useWorkspace();
  const save = useSaveFile();
  const saveRef = useRef(save.mutateAsync);
  useEffect(() => {
    saveRef.current = save.mutateAsync;
  });
  const handle = useRef<IWorkspaceModelsHandle | null>(null);

  const io = useMemo<IWorkspaceModelIo>(
    () => ({
      read: (path, hash) => fetchWorkspaceFileText(queryClient, path, hash),
      save: async (path, content) => {
        const version = queryClient.getQueryData<IWorkingCopy>(WORKSPACE_QUERY_KEY)?.version;
        if (version === undefined) throw new Error(tStatic(FUNCTION_APP_MODULE, "WORKBENCH.MODEL_NOT_LOADED"));
        await saveRef.current({ path, content, expectedVersion: version });
      },
      onSaveError: (path, error) =>
        showErrorToast({ errors: tStatic(FUNCTION_APP_MODULE, "WORKBENCH.MODEL_SAVE_ERROR", { path, reason: errorInfo(error).message ?? tStatic(FUNCTION_APP_MODULE, "WORKBENCH.MODEL_SAVE_FAILED") }) }),
    }),
    [queryClient],
  );

  const files = useMemo<IModelFile[]>(
    () =>
      (workspace?.files ?? [])
        .filter((file) => file.status !== "deleted")
        .map((file) => ({ path: file.path, hash: file.hash ?? null })),
    [workspace?.files],
  );

  const latestFiles = useRef(files);
  useEffect(() => {
    latestFiles.current = files;
  });

  useEffect(() => {
    if (!monaco) return undefined;
    const acquired = acquireWorkspaceModels(monaco, io);
    handle.current = acquired;
    acquired.sync(latestFiles.current).catch(() => undefined);
    return () => {
      handle.current = null;
      acquired.release();
    };
  }, [monaco, io]);

  useEffect(() => {
    handle.current?.sync(files).catch(() => undefined);
  }, [files]);
};
