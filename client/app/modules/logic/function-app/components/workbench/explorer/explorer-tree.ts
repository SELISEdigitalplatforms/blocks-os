import { WORKSPACE_PATHS } from "@/modules/logic/function-app/constants/function-app.constant";
import type { IWorkingCopy, IWorkspaceFile } from "@/modules/logic/function-app/types/function-app.types";
import { isHiddenSettingsFile, markOf, renamedPaths, type ChangeMark } from "@/modules/logic/function-app/utils/workspace";

export interface IExplorerFile {
  type: "file";
  path: string;
  name: string;
  mark: ChangeMark | null;
}

export interface IExplorerFolder {
  type: "folder";
  /** With a trailing `/`, e.g. `lib/payments/`. */
  path: string;
  name: string;
  /** functions/, middleware/ and lib/ are fixed: always shown, never renamed or deleted. */
  isRoot: boolean;
  children: IExplorerNode[];
  /** The strongest mark of any file inside (for the folder's colored dot). */
  mark: ChangeMark | null;
}

export type IExplorerNode = IExplorerFile | IExplorerFolder;

export interface IExplorerRow {
  node: IExplorerNode;
  depth: number;
  expanded: boolean;
}

export const EXPLORER_ROOTS = [WORKSPACE_PATHS.FUNCTIONS, WORKSPACE_PATHS.MIDDLEWARE, WORKSPACE_PATHS.LIB] as const;

/** Conflict wins, then modified, deleted, renamed, added: the folder dot shows the change that needs the most attention. */
const MARK_WEIGHT: Record<ChangeMark, number> = { C: 5, M: 4, D: 3, R: 2, A: 1 };

const strongest = (marks: (ChangeMark | null)[]) =>
  marks.reduce<ChangeMark | null>((best, mark) => (mark && (!best || MARK_WEIGHT[mark] > MARK_WEIGHT[best]) ? mark : best), null);

export const nameOf = (path: string) => (path.endsWith("/") ? path.slice(0, -1) : path).split("/").at(-1) ?? path;

/** The folder a path sits in, with a trailing `/` ("" for a root file). */
export const parentOf = (path: string) => {
  const trimmed = path.endsWith("/") ? path.slice(0, -1) : path;
  return trimmed.slice(0, trimmed.lastIndexOf("/") + 1);
};

/** The mark of a listed file: R for the new path of a rename, else its own change mark. */
type MarkFor = (file: IWorkspaceFile) => ChangeMark | null;

const fileNode = (file: IWorkspaceFile, markFor: MarkFor): IExplorerFile => ({
  type: "file",
  path: file.path,
  name: nameOf(file.path),
  mark: markFor(file),
});

const byName = (a: IExplorerNode, b: IExplorerNode) => a.name.localeCompare(b.name);

/** One folder and everything under it: sub-folders first, then files, each by name. */
const folderNode = (path: string, files: IWorkspaceFile[], markFor: MarkFor, isRoot: boolean): IExplorerFolder => {
  const direct = files.filter((file) => !file.path.slice(path.length).includes("/"));
  const subNames = [...new Set(files.filter((file) => !direct.includes(file)).map((file) => file.path.slice(path.length).split("/")[0]))];
  const folders = subNames
    .map((name) => folderNode(`${path}${name}/`, files.filter((file) => file.path.startsWith(`${path}${name}/`)), markFor, false))
    .sort(byName);
  const fileNodes = direct.map((file) => fileNode(file, markFor)).sort(byName);
  const children: IExplorerNode[] = [...folders, ...fileNodes];
  return { type: "folder", path, name: nameOf(path), isRoot, children, mark: strongest(children.map((child) => child.mark)) };
};

/**
 * Files the explorer lists: not deleted ones (Source Control lists those), not the OS settings files
 * (`.blocks/functions/`, `.blocks/middleware/`) and not package.json (edited as packages). `.blocks/actions.json` is
 * listed: the person edits it.
 */
const isListed = (file: IWorkspaceFile) =>
  file.status !== "deleted" && !isHiddenSettingsFile(file.path) && file.path !== WORKSPACE_PATHS.PACKAGE_JSON;

/**
 * The explorer tree of the working copy: functions/, middleware/ and lib/ (always, even when empty), then the root files
 * such as init.ts.
 */
export const buildExplorerTree = (copy: IWorkingCopy | undefined): IExplorerNode[] => {
  const files = (copy?.files ?? []).filter(isListed);
  const conflicts = copy?.conflicts ?? [];
  const renamed = renamedPaths(copy);
  const markFor: MarkFor = (file) => (renamed.has(file.path) ? "R" : markOf(file, conflicts));
  const roots = EXPLORER_ROOTS.map((root) => folderNode(root, files.filter((file) => file.path.startsWith(root)), markFor, true));
  const rootFiles = files
    .filter((file) => !EXPLORER_ROOTS.some((root) => file.path.startsWith(root)))
    .map((file) => fileNode(file, markFor))
    .sort(byName);
  return [...roots, ...rootFiles];
};

/** The rows on screen: a folder's children show only while it is expanded. */
export const visibleRows = (nodes: readonly IExplorerNode[], expanded: ReadonlySet<string>, depth = 0): IExplorerRow[] =>
  nodes.flatMap((node) => {
    if (node.type === "file") return [{ node, depth, expanded: false }];
    const isOpen = expanded.has(node.path);
    const row: IExplorerRow = { node, depth, expanded: isOpen };
    return isOpen ? [row, ...visibleRows(node.children, expanded, depth + 1)] : [row];
  });

/** Every folder on the way to a path, so revealing a file opens its parents. */
export const ancestorsOf = (path: string) => {
  const parts = path.split("/").slice(0, -1);
  return parts.map((_, index) => `${parts.slice(0, index + 1).join("/")}/`);
};

/** Paths of every file inside a folder (for a folder delete or rename). */
export const filesUnder = (copy: IWorkingCopy | undefined, folder: string) =>
  (copy?.files ?? []).filter((file) => file.status !== "deleted" && file.path.startsWith(folder)).map((file) => file.path);
