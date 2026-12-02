import { useMemo } from "react";
import { useWorkspaceSnapshot } from "@/modules/logic/function-app/hooks/use-workspace-snapshot";
import type { IFunctionEntry, IMiddlewareEntry } from "@/modules/logic/function-app/types/settings.types";
import { parseFunctionSettings, parseMiddlewareSettings, toFunctionEntry, toMiddlewareEntry } from "@/modules/logic/function-app/utils/settings-files";
import {
  functionIds,
  functionSettingsFile,
  markOf,
  middlewareNameOf,
  middlewareSettingsFile,
  type ChangeMark,
} from "@/modules/logic/function-app/utils/workspace";

export interface IMiddlewareRow {
  entry: IMiddlewareEntry;
  mark: ChangeMark | null;
  deleted: boolean;
}

/**
 * The functions and middleware of the working copy, read from their settings files (defaults filled like the build
 * does). Deleted middleware is kept as a row so the list can show it until the commit.
 */
export const useAppModel = () => {
  const { workspace, snapshot, isLoading, isError, refetch } = useWorkspaceSnapshot();

  const functions = useMemo<IFunctionEntry[]>(
    () => functionIds(workspace).map((id) => toFunctionEntry(id, parseFunctionSettings(snapshot.get(functionSettingsFile(id))))),
    [workspace, snapshot],
  );

  const middleware = useMemo<IMiddlewareRow[]>(() => {
    const files = (workspace?.files ?? []).filter((file) => middlewareNameOf(file.path) !== null);
    return files.map((file) => {
      const name = middlewareNameOf(file.path) as string;
      const settingsText = snapshot.get(middlewareSettingsFile(name));
      return {
        entry: toMiddlewareEntry(name, parseMiddlewareSettings(settingsText)),
        mark: markOf(file, workspace?.conflicts ?? []),
        deleted: file.status === "deleted",
      };
    });
  }, [workspace, snapshot]);

  const active = useMemo(() => middleware.filter((row) => !row.deleted).map((row) => row.entry), [middleware]);

  return { workspace, snapshot, functions, middleware, activeMiddleware: active, isLoading, isError, refetch };
};
