import { useMemo } from "react";
import { useWorkspace, useWorkspaceDiff } from "@/modules/logic/function-app/hooks/use-workspace";
import { useFunctionAppSettings } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import type { IWorkspaceDiffEntry } from "@/modules/logic/function-app/types/function-app.types";

/** Path → content of every file of a snapshot. */
export type Snapshot = ReadonlyMap<string, string>;

const EMPTY: Snapshot = new Map();

/** A commit's files from its diff against nothing (every file arrives as added, with content). */
export const snapshotOf = (entries: readonly IWorkspaceDiffEntry[] | undefined): Snapshot =>
  new Map((entries ?? []).filter((entry) => entry.newContent !== null).map((entry) => [entry.path, entry.newContent as string]));

/** The base snapshot with the uncommitted changes laid over it. */
export const applyChanges = (base: Snapshot, changes: readonly IWorkspaceDiffEntry[] | undefined): Snapshot => {
  const result = new Map(base);
  (changes ?? []).forEach((change) => {
    if (change.status === "deleted" || change.newContent === null) result.delete(change.path);
    else result.set(change.path, change.newContent);
  });
  return result;
};

/**
 * Contents of every file of the working copy in two calls: the base commit's files (immutable, cached for good) plus
 * the uncommitted changes. The list, middleware, packages and configuration screens read settings and imports from it.
 */
export const useWorkspaceSnapshot = (options?: { enabled?: boolean }) => {
  const allowed = options?.enabled ?? true;
  const workspace = useWorkspace();
  const baseCommitId = workspace.data?.baseCommitId ?? null;
  const base = useWorkspaceDiff("", baseCommitId, { enabled: allowed && !!baseCommitId });
  const changes = useWorkspaceDiff(null, null, { enabled: allowed && workspace.isSuccess });
  const snapshot = useMemo(
    () => applyChanges(baseCommitId ? snapshotOf(base.data) : EMPTY, changes.data),
    [base.data, baseCommitId, changes.data],
  );
  const isLoading = workspace.isLoading || (!!baseCommitId && base.isLoading) || changes.isLoading;
  const isError = workspace.isError || base.isError || changes.isError;
  const refetch = () => Promise.all([workspace.refetch(), changes.refetch(), baseCommitId ? base.refetch() : null]);
  return { workspace: workspace.data, snapshot, isLoading, isError, refetch };
};

/** The files of the commit that is live (deployed), or null before the first deploy. */
export const useDeployedSnapshot = () => {
  const settings = useFunctionAppSettings();
  const deployedCommitId = settings.data?.deployedCommitId ?? null;
  const deployed = useWorkspaceDiff("", deployedCommitId, { enabled: !!deployedCommitId });
  const snapshot = useMemo(() => (deployedCommitId ? snapshotOf(deployed.data) : null), [deployed.data, deployedCommitId]);
  return { settings: settings.data, deployedCommitId, snapshot };
};
