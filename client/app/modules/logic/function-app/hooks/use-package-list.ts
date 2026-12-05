import { useMemo } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { tStatic } from "@seliseblocks/genesis-os";
import { showErrorToast, showInfoToast } from "@/hooks/use-toast";
import { FUNCTION_APP_MODULE, WORKSPACE_PATHS } from "@/modules/logic/function-app/constants/function-app.constant";
import { refreshWorkspace, useSaveFile, useWorkspaceFile } from "@/modules/logic/function-app/hooks/use-workspace";
import { useWorkspaceSnapshot } from "@/modules/logic/function-app/hooks/use-workspace-snapshot";
import { errorInfo, isStaleVersion } from "@/modules/logic/function-app/utils/errors";
import { parsePackages, replacePackage, writePackages } from "@/modules/logic/function-app/utils/package-json";
import { markOf } from "@/modules/logic/function-app/utils/workspace";

/**
 * The workspace package list (`package.json` dependencies) and its edits. Each edit writes `package.json` with the
 * working copy version; a stale version (changed in another tab) reloads the list and asks to try again instead of
 * overwriting the other change.
 */
export const usePackageList = () => {
  const queryClient = useQueryClient();
  const { workspace, snapshot, isLoading } = useWorkspaceSnapshot();
  const save = useSaveFile();
  const text = snapshot.get(WORKSPACE_PATHS.PACKAGE_JSON);
  const packages = useMemo(() => parsePackages(text), [text]);
  const file = workspace?.files.find((item) => item.path === WORKSPACE_PATHS.PACKAGE_JSON);
  const base = useWorkspaceFile(WORKSPACE_PATHS.PACKAGE_JSON, {
    commitId: workspace?.baseCommitId,
    enabled: !!workspace?.baseCommitId && !!file && file.status !== "added",
  });
  const basePackages = parsePackages(base.data?.content);
  const added = new Set(Object.keys(packages).filter((name) => !Object.hasOwn(basePackages, name)));
  const mark = file ? markOf(file, workspace?.conflicts ?? []) : null;

  /** Writes the new list; false when it was not saved. */
  const write = async (next: Record<string, string>): Promise<boolean> => {
    if (!workspace) return false;
    try {
      await save.mutateAsync({ path: WORKSPACE_PATHS.PACKAGE_JSON, content: writePackages(text, next), expectedVersion: workspace.version });
      return true;
    } catch (error) {
      if (isStaleVersion(error)) {
        await refreshWorkspace(queryClient);
        showInfoToast({ description: tStatic(FUNCTION_APP_MODULE, "PACKAGES.STALE") });
      } else {
        showErrorToast({ errors: errorInfo(error).message ?? tStatic(FUNCTION_APP_MODULE, "FILES.SAVE_FAILED") });
      }
      return false;
    }
  };

  const add = (name: string, version: string) => write({ ...packages, [name]: version });
  const setVersion = (name: string, version: string) => write({ ...packages, [name]: version });
  const remove = (name: string) => {
    const next = { ...packages };
    delete next[name];
    return write(next);
  };

  /** One write: drops `from` and adds `to` at `version` (the old SDK package name becomes the current one). */
  const replace = (from: string, to: string, version: string) => write(replacePackage(packages, from, to, version));

  return { packages, text, added, mark, isLoading, isSaving: save.isPending, add, setVersion, remove, replace, snapshot };
};
