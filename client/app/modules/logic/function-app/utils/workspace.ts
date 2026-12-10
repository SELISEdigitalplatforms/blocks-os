import { WORKSPACE_PATHS as P } from "@/modules/logic/function-app/constants/function-app.constant";
import type { IWorkingCopy, IWorkspaceFile } from "@/modules/logic/function-app/types/function-app.types";

/** The letter a changed file carries: Added, Modified, Deleted, or Conflict (a merge left markers). */
export type ChangeMark = "A" | "M" | "D" | "C";

/**
 * Reads files in up to 4 sub-folders under functions/, middleware/ and lib/ (server WorkspacePathRules); the id is the
 * file name. How deep a NEW file may go is the build's rule (`maxSubFoldersOf`).
 */
const FOLDERS = "(?:[A-Za-z0-9_-][A-Za-z0-9._-]{0,63}/){0,4}";
const FUNCTION_FILE = new RegExp(`^functions/${FOLDERS}([a-z0-9][a-z0-9-]{0,62})\\.ts$`);
const MIDDLEWARE_FILE = new RegExp(`^middleware/${FOLDERS}([A-Za-z0-9_-]{1,64})\\.ts$`);
const FUNCTION_SETTINGS_FILE = /^\.blocks\/functions\/([a-z0-9][a-z0-9-]{0,62})\.json$/;
const MIDDLEWARE_SETTINGS_FILE = /^\.blocks\/middleware\/([A-Za-z0-9_-]{1,64})\.json$/;

export const functionIdOf = (path: string) => FUNCTION_FILE.exec(path)?.[1] ?? null;
export const middlewareNameOf = (path: string) => MIDDLEWARE_FILE.exec(path)?.[1] ?? null;
export const functionIdOfSettings = (path: string) => FUNCTION_SETTINGS_FILE.exec(path)?.[1] ?? null;
export const middlewareNameOfSettings = (path: string) => MIDDLEWARE_SETTINGS_FILE.exec(path)?.[1] ?? null;

export const functionFile = (id: string) => `${P.FUNCTIONS}${id}.ts`;
export const functionSettingsFile = (id: string) => `${P.FUNCTION_SETTINGS}${id}.json`;
export const middlewareFile = (name: string) => `${P.MIDDLEWARE}${name}.ts`;
export const middlewareSettingsFile = (name: string) => `${P.MIDDLEWARE_SETTINGS}${name}.json`;

/** Function id → its file, for the files that exist (a function may sit in a sub-folder). */
export const functionPaths = (paths: Iterable<string>) => {
  const map = new Map<string, string>();
  for (const path of paths) {
    const id = functionIdOf(path);
    if (id && !map.has(id)) map.set(id, path);
  }
  return map;
};

/** Middleware name → its file, for the files that exist. */
export const middlewarePaths = (paths: Iterable<string>) => {
  const map = new Map<string, string>();
  for (const path of paths) {
    const name = middlewareNameOf(path);
    if (name && !map.has(name)) map.set(name, path);
  }
  return map;
};

/** The file of a function in the working copy (falls back to `functions/<id>.ts`). */
export const functionPathIn = (copy: IWorkingCopy | undefined, id: string) =>
  functionPaths(presentFiles(copy).map((file) => file.path)).get(id) ?? functionFile(id);

export const middlewarePathIn = (copy: IWorkingCopy | undefined, name: string) =>
  middlewarePaths(presentFiles(copy).map((file) => file.path)).get(name) ?? middlewareFile(name);

export const isSettingsFile = (path: string) => path.startsWith(P.SETTINGS);

/** The declared actions file: it lives in `.blocks/` but is a file the person edits, so the tree lists it. */
export const isActionsFile = (path: string) => path === P.ACTIONS;

/** Settings files with their own editor (`.blocks/functions/`, `.blocks/middleware/`): not listed in the file tree. */
export const isHiddenSettingsFile = (path: string) => isSettingsFile(path) && !isActionsFile(path);

/** Source files the builder gets (not OS settings, not the actions file, not package.json). */
export const isSourceFile = (path: string) => !isSettingsFile(path) && path !== P.PACKAGE_JSON;

export const markOf = (file: Pick<IWorkspaceFile, "path" | "status">, conflicts: readonly string[]): ChangeMark | null => {
  if (conflicts.includes(file.path)) return "C";
  if (file.status === "added") return "A";
  if (file.status === "modified") return "M";
  if (file.status === "deleted") return "D";
  return null;
};

/** Every file that differs from the base commit, plus the ones with open conflicts. */
export const changedFiles = (copy: IWorkingCopy | undefined) =>
  (copy?.files ?? []).filter((file) => file.status !== "unchanged" || copy?.conflicts.includes(file.path));

export const changeCount = (copy: IWorkingCopy | undefined) => changedFiles(copy).length;

/** The files that still exist in the working copy (a deleted one is only listed as a change). */
export const presentFiles = (copy: IWorkingCopy | undefined) =>
  (copy?.files ?? []).filter((file) => file.status !== "deleted");

export const functionIds = (copy: IWorkingCopy | undefined) =>
  presentFiles(copy)
    .map((file) => functionIdOf(file.path))
    .filter((id): id is string => id !== null)
    .sort((a, b) => a.localeCompare(b));

export const middlewareNames = (copy: IWorkingCopy | undefined) =>
  presentFiles(copy)
    .map((file) => middlewareNameOf(file.path))
    .filter((name): name is string => name !== null)
    .sort((a, b) => a.localeCompare(b));

export interface IFileTreeGroup {
  /** `functions/`, `middleware/`, `lib/`, or "" for the root files (init.ts, package.json). */
  folder: string;
  files: IWorkspaceFile[];
}

const GROUP_ORDER = [P.FUNCTIONS, P.MIDDLEWARE, P.LIB, ""];

const groupOf = (path: string) => GROUP_ORDER.find((folder) => folder !== "" && path.startsWith(folder)) ?? "";

/**
 * The Files tab tree: functions, middleware, lib, then the root files. Settings files (`.blocks/functions/`,
 * `.blocks/middleware/`) are edited on the function and middleware pages, so they are not listed; their changes still
 * count and are committed. The actions file (`.blocks/actions.json`) is listed as a root file.
 */
export const fileTree = (copy: IWorkingCopy | undefined, filter = ""): IFileTreeGroup[] => {
  const needle = filter.trim().toLowerCase();
  const files = (copy?.files ?? [])
    .filter((file) => !isHiddenSettingsFile(file.path))
    .filter((file) => !needle || file.path.toLowerCase().includes(needle))
    .sort((a, b) => a.path.localeCompare(b.path));
  return GROUP_ORDER.map((folder) => ({ folder, files: files.filter((file) => groupOf(file.path) === folder) })).filter(
    (group) => group.files.length > 0,
  );
};

/** The name a tree row shows: the path without its group folder. */
export const fileLabel = (path: string) => {
  const folder = groupOf(path);
  return folder ? path.slice(folder.length) : path;
};

/** Monaco language of a workspace file. */
export const languageOf = (path: string): "typescript" | "json" => (path.endsWith(".json") ? "json" : "typescript");

/** Lines added and removed between two texts (a plain line multiset count, for the "+6 −3" badges). */
export const lineDelta = (oldText: string | null | undefined, newText: string | null | undefined) => {
  const before = oldText ? oldText.split("\n") : [];
  const after = newText ? newText.split("\n") : [];
  const counts = new Map<string, number>();
  before.forEach((line) => counts.set(line, (counts.get(line) ?? 0) + 1));
  let added = 0;
  after.forEach((line) => {
    const left = counts.get(line) ?? 0;
    if (left > 0) counts.set(line, left - 1);
    else added += 1;
  });
  const removed = [...counts.values()].reduce((sum, value) => sum + value, 0);
  return { added, removed };
};
