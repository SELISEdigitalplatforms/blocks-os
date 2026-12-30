import { useMemo } from "react";
import { privateKindOf, resourceOf, callerModeOf } from "@/modules/logic/function-app/components/settings-editor/model/function-access";
import { useVersionFiles } from "@/modules/logic/function-app/components/scm/use-scm";
import { usePermissionLookup } from "@/modules/logic/function-app/hooks/use-function-permission";
import type { IWorkspaceDiffEntry } from "@/modules/logic/function-app/types/function-app.types";
import { parseFunctionSettings } from "@/modules/logic/function-app/utils/settings-files";
import { functionIdOfSettings } from "@/modules/logic/function-app/utils/workspace";

/** Function id to its permission, for the Private functions of a version that have one. Public ones need none. */
export const privateResourcesOf = (files: readonly IWorkspaceDiffEntry[] | undefined): Map<string, string> => {
  const resources = new Map<string, string>();
  for (const file of files ?? []) {
    const functionId = functionIdOfSettings(file.path);
    if (!functionId || file.newContent === null) continue;
    const settings = parseFunctionSettings(file.newContent);
    const resource = callerModeOf(settings) === "private" && privateKindOf(settings) === "resource" ? resourceOf(settings) : undefined;
    if (resource) resources.set(functionId, resource);
  }
  return resources;
};

/** Function ids with a settings file in the version. */
const functionIdsOf = (files: readonly IWorkspaceDiffEntry[] | undefined) =>
  new Set((files ?? []).filter((file) => file.newContent !== null).map((file) => functionIdOfSettings(file.path)).filter((id): id is string => id !== null));

export interface IDeployAccessCheck {
  /** Private functions whose permission IAM does not have: the deploy is blocked. */
  missing: string[];
  /** Live functions with a permission that the version removes (the permission stays in IAM). */
  removed: string[];
  isChecking: boolean;
  /** IAM could not be read: not blocked here, the fn service checks again. */
  checkFailed: boolean;
}

/**
 * Before a deploy: every Private function of the version must have its permission in IAM (same lookup as the Trigger
 * page), and which live functions with a permission the version removes.
 */
export const useDeployAccessCheck = (commitId: string | null, liveId: string | null): IDeployAccessCheck => {
  const { data: files, isLoading } = useVersionFiles(commitId);
  const { data: liveFiles } = useVersionFiles(liveId && liveId !== commitId ? liveId : null);
  const resources = useMemo(() => privateResourcesOf(files), [files]);
  const lookup = usePermissionLookup([...resources.values()], !!files);

  const missing = lookup.data ? [...resources].filter(([, resource]) => !lookup.data.has(resource)).map(([id]) => id).sort((a, b) => a.localeCompare(b)) : [];
  const kept = functionIdsOf(files);
  const removed = files
    ? [...privateResourcesOf(liveFiles).keys()].filter((id) => !kept.has(id)).sort((a, b) => a.localeCompare(b))
    : [];
  return { missing, removed, isChecking: isLoading || lookup.isLoading, checkFailed: lookup.isError };
};
