import type { IBuildFinding, IDeployEntry, IWorkspaceCommit, WorkspaceFileStatus } from "@/modules/logic/function-app/types/function-app.types";

/** `to` value that means the working copy (the person's unsaved changes). */
export const DRAFT = "draft";

/** One changed file of a compare, without contents (`GET workspace/diff/summary`). */
export interface IDiffSummaryEntry {
  path: string;
  status: WorkspaceFileStatus;
}

/** What to compare: commit ids or `draft`; no `from` = nothing (every file added). */
export interface IDiffQuery {
  from?: string | null;
  to?: string | null;
  path?: string | null;
}

/** `POST workspace/update`: the newest saved version was merged into the draft; `conflicts` still need a choice. */
export interface IWorkspaceUpdateResult {
  version: number;
  conflicts: string[];
}

/** `GET workspace/conflicts?path=`: the three sides of one conflict and the merged file (null = file absent). */
export interface IConflictView {
  path: string;
  baseCommitId: string | null;
  theirsCommitId: string | null;
  base: string | null;
  theirs: string | null;
  yours: string | null;
  merged: string | null;
}

/** `POST workspace/commit` and `versions/{id}/restore`. `committed` false = conflicts were left in the draft. */
export interface ISaveVersionResult {
  committed: boolean;
  commit: IWorkspaceCommit | null;
  conflicts: string[];
  version: number;
}

/** A deploy of the list with its build result. */
export interface IDeployListItem extends IDeployEntry {
  buildStatus: string | null;
  errorCount: number;
  warningCount: number;
  findings: IBuildFinding[];
}

/** `GET config-status`: which config values and secrets have a value (never the value). */
export interface IConfigStatus {
  config: Record<string, { set: boolean }>;
  secrets: Record<string, { set: boolean }>;
}

/** A config value or secret the code reads that has no value. */
export interface IMissingValue {
  name: string;
  kind: "config" | "secret";
}
