import { isStaleVersion } from "@/modules/logic/function-app/utils/errors";
import type { IWorkspaceCommit } from "@/modules/logic/function-app/types/function-app.types";
import { DRAFT, type IMissingValue } from "@/modules/logic/function-app/components/scm/scm.types";
import type { IConfigStatus } from "@/modules/logic/function-app/types/function-app.types";

/* ------------------------------------------------------------------ version labels */

export type VersionBadge = "live" | "previous" | null;

/** "Live" for the version that runs now, "Previous live" for the one before it (the roll back target). */
export const versionBadge = (
  commitId: string,
  live: { deployedCommitId: string | null; previousCommitId: string | null } | null | undefined,
): VersionBadge => {
  if (!live) return null;
  if (commitId === live.deployedCommitId) return "live";
  if (commitId === live.previousCommitId) return "previous";
  return null;
};

/** Version number from its place in the newest-first history: the newest of `total` versions is `v<total>`. */
export const versionNumber = (index: number, total: number) => Math.max(1, total - index);

/** Numbers of every loaded version by id. */
export const versionNumbers = (versions: readonly IWorkspaceCommit[], total: number) =>
  new Map(versions.map((version, index) => [version.id, versionNumber(index, total)]));

/**
 * The versions a deploy of `selectedId` would bring live: from the selected one down to (and with) the live one, newest
 * first. Nothing live yet, or live not loaded: the selected one and everything older that is loaded.
 */
export const versionsSinceLive = (versions: readonly IWorkspaceCommit[], selectedId: string, liveId: string | null) => {
  const start = versions.findIndex((version) => version.id === selectedId);
  if (start < 0) return [];
  const live = liveId ? versions.findIndex((version) => version.id === liveId) : -1;
  if (live >= 0 && live < start) return versions.slice(start, start + 1);
  return live >= 0 ? versions.slice(start, live + 1) : versions.slice(start);
};

/** A readable name from an author's email ("nadia.rahman@x" → "nadia.rahman"); the id when there is no email. */
export const authorName = (email: string | null | undefined, fallback = "") => {
  if (!email) return fallback;
  const at = email.indexOf("@");
  return at > 0 ? email.slice(0, at) : email;
};

/* ------------------------------------------------------------------ diff tabs */

export interface IDiffTarget {
  path: string;
  /** Commit id, or null for "nothing" (the file is new). */
  from: string | null;
  /** Commit id or `draft`. */
  to: string;
}

const SEPARATOR = "|";

/** The `diff` editor tab's target: `<from>|<to>|<path>` (paths never hold `|`). */
export const encodeDiffTarget = ({ path, from, to }: IDiffTarget) => [from ?? "", to, path].join(SEPARATOR);

export const decodeDiffTarget = (target: string): IDiffTarget | null => {
  const [from, to, ...rest] = target.split(SEPARATOR);
  const path = rest.join(SEPARATOR);
  if (!to || !path) return null;
  return { from: from || null, to, path };
};

export const isDraft = (id: string | null | undefined) => id === DRAFT;

/** The file name and its folder, as the change list shows them. */
export const splitPath = (path: string) => {
  const at = path.lastIndexOf("/");
  return at < 0 ? { name: path, folder: "" } : { name: path.slice(at + 1), folder: path.slice(0, at) };
};

/* ------------------------------------------------------------------ revert one change block */

/** Monaco's `ILineChange` lines (1-based; an end of 0 = no lines on that side). */
export interface ILineChange {
  originalStartLineNumber: number;
  originalEndLineNumber: number;
  modifiedStartLineNumber: number;
  modifiedEndLineNumber: number;
}

/** The modified text with one change block put back to the original's lines. */
export const revertChange = (original: string, modified: string, change: ILineChange) => {
  const originalLines = original.split("\n");
  const modifiedLines = modified.split("\n");
  const restored =
    change.originalEndLineNumber > 0
      ? originalLines.slice(change.originalStartLineNumber - 1, change.originalEndLineNumber)
      : [];
  // Pure insert: modified lines start..end are new. Pure delete: the original lines go back after modifiedStart.
  const removeFrom = change.modifiedEndLineNumber > 0 ? change.modifiedStartLineNumber - 1 : change.modifiedStartLineNumber;
  const removeCount = change.modifiedEndLineNumber > 0 ? change.modifiedEndLineNumber - change.modifiedStartLineNumber + 1 : 0;
  const result = [...modifiedLines];
  result.splice(removeFrom, removeCount, ...restored);
  return result.join("\n");
};

/** Very large files are not compared in the editor (Monaco slows down); they open as files instead. */
export const MAX_DIFF_CHARS = 1_000_000;

export const isTooLargeToCompare = (...texts: (string | null | undefined)[]) =>
  texts.reduce((sum, text) => sum + (text?.length ?? 0), 0) > MAX_DIFF_CHARS;

/* ------------------------------------------------------------------ stale version */

/** Thrown when the draft changed elsewhere (another tab or person) while the action ran: nothing was written. */
export class StaleDraftError extends Error {
  constructor() {
    super("stale-draft");
    this.name = "StaleDraftError";
  }
}

/**
 * Runs a change with the draft version. A 409 "stale version" means the draft changed since the screen read it: the
 * change is NOT sent again with a newer version (that would silently overwrite the other change). It throws
 * `StaleDraftError`; the screen reloads the draft and the person decides (look, then do it again, or leave it). Other
 * errors pass through.
 */
export const withStaleRetry = async <T>(version: number, run: (version: number) => Promise<T>): Promise<T> => {
  try {
    return await run(version);
  } catch (error) {
    if (isStaleVersion(error)) throw new StaleDraftError();
    throw error;
  }
};

/** No answer at all (offline, network, server down) rather than a refusal with a status. */
export const isOffline = (error: unknown) => {
  const status = (error as { status?: unknown } | null)?.status;
  return typeof status !== "number" || status === 0;
};

/* ------------------------------------------------------------------ values the code reads */

const valueSet = (map: Record<string, { set: boolean }> | undefined, name: string) => {
  if (!map) return true;
  const key = Object.keys(map).find((item) => item.toLowerCase() === name.toLowerCase());
  return key ? map[key].set : true;
};

/** Config values and secrets the code reads that have no value (unknown names count as set: nothing to warn). */
export const missingValues = (status: IConfigStatus | null | undefined, names: readonly string[], secrets: readonly string[]): IMissingValue[] => {
  if (!status) return [];
  return [
    ...secrets.filter((name) => !valueSet(status.secrets, name)).map((name) => ({ name, kind: "secret" as const })),
    ...names.filter((name) => !valueSet(status.config, name)).map((name) => ({ name, kind: "config" as const })),
  ];
};
