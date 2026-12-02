import type { FunctionStatus } from "@/modules/logic/functions/types/function.types";
import type { IFunctionAppSettings, IWorkingCopy } from "@/modules/logic/function-app/types/function-app.types";
import type { IFunctionEntry } from "@/modules/logic/function-app/types/settings.types";
import { missingSecretsIn } from "@/modules/logic/function-app/utils/code-scan";
import { parseFunctionSettings, toFunctionEntry } from "@/modules/logic/function-app/utils/settings-files";
import {
  functionFile,
  functionIds,
  functionSettingsFile,
  markOf,
  type ChangeMark,
} from "@/modules/logic/function-app/utils/workspace";

export interface IFunctionRow {
  id: string;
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

const statusOf = (id: string, deployed: Snapshot | null, settings: IFunctionAppSettings | undefined): FunctionStatus => {
  if (settings?.pausedFunctions.includes(id)) return "Paused";
  return deployed?.has(functionFile(id)) ? "Live" : "Draft";
};

const markFor = (id: string, copy: IWorkingCopy): ChangeMark | null => {
  const find = (path: string) => copy.files.find((file) => file.path === path);
  const code = find(functionFile(id));
  const own = code ? markOf(code, copy.conflicts) : null;
  if (own) return own;
  const settingsFile = find(functionSettingsFile(id));
  return settingsFile && markOf(settingsFile, copy.conflicts) ? "M" : null;
};

const differsFromDeployed = (id: string, snapshot: Snapshot, deployed: Snapshot | null) => {
  if (!deployed) return false;
  return [functionFile(id), functionSettingsFile(id)].some((path) => (snapshot.get(path) ?? null) !== (deployed.get(path) ?? null));
};

/** One row per function file of the working copy, sorted by id. */
export const functionRows = (
  copy: IWorkingCopy | undefined,
  snapshot: Snapshot,
  deployed: Snapshot | null,
  settings: IFunctionAppSettings | undefined,
): IFunctionRow[] => {
  if (!copy) return [];
  return functionIds(copy).map((id) => {
    const fileSettings = parseFunctionSettings(snapshot.get(functionSettingsFile(id)));
    const status = statusOf(id, deployed, settings);
    return {
      id,
      entry: toFunctionEntry(id, fileSettings),
      status,
      mark: markFor(id, copy),
      hasUndeployedChanges: status !== "Draft" && differsFromDeployed(id, snapshot, deployed),
      missingSecrets: missingSecretsIn(snapshot.get(functionFile(id)) ?? "", settings?.secretNames ?? []),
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
      if (trigger === "action") return actions.length ? `Action · ${actions.join(", ")}` : "Action";
      if (trigger === "schedule") return "Schedule";
      return "WebSocket";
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
