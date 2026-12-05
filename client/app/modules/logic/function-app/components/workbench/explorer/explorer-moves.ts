import type { IWorkingCopy } from "@/modules/logic/function-app/types/function-app.types";
import { filesUnder, parentOf } from "@/modules/logic/function-app/components/workbench/explorer/explorer-tree";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import { newFilePath, type NewFileProblem } from "@/modules/logic/function-app/utils/new-file";
import {
  functionIdOf,
  functionSettingsFile,
  middlewareNameOf,
  middlewareSettingsFile,
  presentFiles,
} from "@/modules/logic/function-app/utils/workspace";

export interface IMove {
  from: string;
  to: string;
}

const FOLDER_NAME = /^[A-Za-z0-9_-][A-Za-z0-9._-]{0,63}$/;

/** The settings file that belongs to a function or middleware file, or null for lib/ and root files. */
export const settingsFileOf = (path: string) => {
  const id = functionIdOf(path);
  if (id) return functionSettingsFile(id);
  const name = middlewareNameOf(path);
  return name ? middlewareSettingsFile(name) : null;
};

const presentSet = (copy: IWorkingCopy | undefined) => new Set(presentFiles(copy).map((file) => file.path));

/**
 * Files to write for a rename or move (`from`/`to` are files, or folders ending in `/`). A function or middleware whose
 * name changes takes its settings file along, so its trigger and middleware choices are kept.
 */
export const planMove = (copy: IWorkingCopy | undefined, from: string, to: string): IMove[] => {
  const present = presentSet(copy);
  const sources = from.endsWith("/") ? filesUnder(copy, from) : [from];
  const moves = sources.map((path) => ({ from: path, to: from.endsWith("/") ? `${to}${path.slice(from.length)}` : to }));
  const companions = moves.flatMap((move) => {
    const oldSettings = settingsFileOf(move.from);
    const newSettings = settingsFileOf(move.to);
    if (!oldSettings || !newSettings || oldSettings === newSettings || !present.has(oldSettings)) return [];
    return [{ from: oldSettings, to: newSettings }];
  });
  return [...moves, ...companions];
};

/** All moves in one `POST workspace/changes` (move ops): all are applied or none, so a rename never half-happens. */
export const moveFiles = async (moves: IMove[], expectedVersion: number) =>
  (await functionAppService.applyChanges(moves.map((item) => ({ op: "move" as const, path: item.from, to: item.to })), expectedVersion)).version;

/** Files a delete removes: the file (or every file in the folder) plus their settings files. */
export const planDelete = (copy: IWorkingCopy | undefined, path: string): string[] => {
  const present = presentSet(copy);
  const files = path.endsWith("/") ? filesUnder(copy, path) : [path];
  const settings = files.map(settingsFileOf).filter((file): file is string => !!file && present.has(file));
  return [...new Set([...files, ...settings])];
};

export type RenameResult = { path: string | null; problem: null } | { path: null; problem: NewFileProblem };

/**
 * The new path for a typed name. Same rules as a new file (name pattern, unique function and middleware names, folder
 * depth). `path: null` with no problem means the name did not change.
 */
export const renameTarget = (copy: IWorkingCopy | undefined, path: string, typed: string): RenameResult => {
  const text = typed.trim();
  if (!text) return { path: null, problem: "NEW_FILE.EMPTY" };
  const parent = parentOf(path);
  if (path.endsWith("/")) {
    if (!FOLDER_NAME.test(text)) return { path: null, problem: "NEW_FILE.BAD_FOLDER" };
    const target = `${parent}${text}/`;
    if (target === path) return { path: null, problem: null };
    const taken = presentFiles(copy).some((file) => file.path.startsWith(target));
    return taken ? { path: null, problem: "NEW_FILE.TAKEN" } : { path: target, problem: null };
  }
  const name = text.replace(/\.ts$/, "");
  if (`${parent}${name}.ts` === path) return { path: null, problem: null };
  if (name.includes("/")) return { path: null, problem: "NEW_FILE.BAD_NAME" };
  return newFilePath(parent, name, copy);
};
