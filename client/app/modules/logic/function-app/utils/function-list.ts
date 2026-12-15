import { tStatic } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import type { FunctionStatus } from "@/modules/logic/functions/types/function.types";
import type { IFunctionAppSettings, IWorkingCopy } from "@/modules/logic/function-app/types/function-app.types";
import type { IFunctionEntry } from "@/modules/logic/function-app/types/settings.types";
import { missingSecretsIn } from "@/modules/logic/function-app/utils/code-scan";
import { parseFunctionSettings, toFunctionEntry } from "@/modules/logic/function-app/utils/settings-files";
import {
  functionFile,
  functionIds,
  functionPaths,
  functionSettingsFile,
  markOf,
  presentFiles,
  type ChangeMark,
} from "@/modules/logic/function-app/utils/workspace";

export interface IFunctionRow {
  id: string;
  /** The code file (a function may sit in a sub-folder of functions/). */
  path: string;
  entry: IFunctionEntry;
  /** Live: in the deployed commit and not paused. Draft: not deployed yet. Paused: turned off in settings. */
  status: FunctionStatus;
  /** Uncommitted change mark of the code file (or of its settings when only those changed). */
  mark: ChangeMark | null;
  /** Code or settings differ from what is live. */
  hasUndeployedChanges: boolean;
  missingSecrets: string[];
  actions: string[];
}

type Snapshot = ReadonlyMap<string, string>;

const markFor = (path: string, id: string, copy: IWorkingCopy): ChangeMark | null => {
  const find = (target: string) => copy.files.find((file) => file.path === target);
  const code = find(path);
  const own = code ? markOf(code, copy.conflicts) : null;
  if (own) return own;
  const settingsFile = find(functionSettingsFile(id));
  return settingsFile && markOf(settingsFile, copy.conflicts) ? "M" : null;
};

/** Code (by id, so a move to another folder is not a change of code) or settings differ from what is live. */
const differsFromDeployed = (id: string, path: string, snapshot: Snapshot, deployed: Snapshot, deployedPath: string) =>
  snapshot.get(path) !== deployed.get(deployedPath) ||
  (snapshot.get(functionSettingsFile(id)) ?? null) !== (deployed.get(functionSettingsFile(id)) ?? null);

/** One row per function file of the working copy, sorted by id. */
export const functionRows = (
  copy: IWorkingCopy | undefined,
  snapshot: Snapshot,
  deployed: Snapshot | null,
  settings: IFunctionAppSettings | undefined,
): IFunctionRow[] => {
  if (!copy) return [];
  const paths = functionPaths(presentFiles(copy).map((file) => file.path));
  const deployedPaths = functionPaths(deployed?.keys() ?? []);
  return functionIds(copy).map((id) => {
    const path = paths.get(id) ?? functionFile(id);
    const deployedPath = deployedPaths.get(id);
    const fileSettings = parseFunctionSettings(snapshot.get(functionSettingsFile(id)));
    let status: FunctionStatus = deployedPath ? "Live" : "Draft";
    if (settings?.pausedFunctions.includes(id)) status = "Paused";
    return {
      id,
      path,
      entry: toFunctionEntry(id, fileSettings),
      status,
      mark: markFor(path, id, copy),
      hasUndeployedChanges: !!deployed && !!deployedPath && differsFromDeployed(id, path, snapshot, deployed, deployedPath),
      missingSecrets: missingSecretsIn(snapshot.get(path) ?? "", settings?.secretNames ?? []),
      actions: Array.isArray(fileSettings.actions) ? fileSettings.actions : [],
    };
  });
};

/** The first route the function answers, or its id path when it declares none; null without an HTTP trigger. */
export const primaryRoute = (entry: IFunctionEntry): { method: string | null; path: string } | null => {
  if (!entry.triggers.includes("http")) return null;
  const first = entry.routes[0];
  return first ? { method: first.method, path: first.path } : { method: null, path: `/${entry.id}` };
};

/** "HTTP · Action iam.user.signed_up · Schedule": how the function is started. */
export const invokedBy = (entry: IFunctionEntry, actions: readonly string[]) =>
  entry.triggers
    .map((trigger) => {
      if (trigger === "http") return "HTTP";
      if (trigger === "action") return actions.length ? tStatic(FUNCTION_APP_MODULE, "LIST.INVOKED_ACTION_NAMES", { names: actions.join(", ") }) : tStatic(FUNCTION_APP_MODULE, "LIST.INVOKED_ACTION");
      if (trigger === "schedule") return tStatic(FUNCTION_APP_MODULE, "LIST.INVOKED_SCHEDULE");
      return tStatic(FUNCTION_APP_MODULE, "LIST.INVOKED_WEBSOCKET");
    })
    .join(" · ");

export interface IFunctionRowFilter {
  search: string;
  status: string;
  sort: string;
}

/** The toolbar's search (id or name), status chip and sort (`Name`, else most recently changed first). */
export const filterRows = (rows: IFunctionRow[], filter: IFunctionRowFilter): IFunctionRow[] => {
  const needle = filter.search.trim().toLowerCase();
  const kept = rows.filter(
    (row) =>
      (!needle || row.id.includes(needle) || row.entry.name.toLowerCase().includes(needle)) &&
      (!filter.status || row.status === filter.status),
  );
  if (filter.sort === "Name") return [...kept].sort((a, b) => a.entry.name.localeCompare(b.entry.name));
  // "Recently updated": uncommitted changes first, then by id (commit times are per file and fetched per row).
  return [...kept].sort((a, b) => Number(!!b.mark) - Number(!!a.mark) || a.id.localeCompare(b.id));
};
