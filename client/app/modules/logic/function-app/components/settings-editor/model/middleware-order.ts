import type { IMiddlewareEntry, IMiddlewareSettings, MiddlewarePhase } from "@/modules/logic/function-app/types/settings.types";
import type { IWorkspaceChangeOp } from "@/modules/logic/function-app/types/functions-editor.types";
import { phaseList, sortMiddleware } from "@/modules/logic/function-app/utils/middleware-match";
import { parseMiddlewareSettings, serializeSettings } from "@/modules/logic/function-app/utils/settings-files";
import { middlewareFile, middlewareSettingsFile } from "@/modules/logic/function-app/utils/workspace";
import { middlewareTemplate } from "@/modules/logic/function-app/constants/templates";

/**
 * Order and phase changes of middleware as file changes. `order` is one number per middleware, shared by all phases
 * and all functions, so a move in one phase list can renumber others: every changed file goes in one batch, so the
 * order is never half written.
 */

/** Gap between orders after a renumber, so a later move by hand has room. */
export const ORDER_STEP = 10;

/** Middleware name → its new settings (only the ones that change). */
export type MiddlewareChanges = Map<string, IMiddlewareSettings>;

const settingsOf = (entry: IMiddlewareEntry): IMiddlewareSettings => ({
  order: entry.order,
  phases: entry.phases,
  ...(entry.match ? { match: entry.match } : {}),
});

/** Renumbers the whole run order 10, 20, 30… and keeps only the middleware whose order changed. */
const renumber = (sequence: readonly IMiddlewareEntry[]): MiddlewareChanges => {
  const changes: MiddlewareChanges = new Map();
  sequence.forEach((entry, index) => {
    const order = (index + 1) * ORDER_STEP;
    if (entry.order !== order) changes.set(entry.name, { ...settingsOf(entry), order });
  });
  return changes;
};

/**
 * Puts one phase's middleware in the given sequence. The phase's members keep the places they hold in the full run
 * order (between the middleware of other phases); only their sequence among those places changes.
 */
export const reorderPhase = (all: readonly IMiddlewareEntry[], phase: MiddlewarePhase, names: readonly string[]): MiddlewareChanges => {
  const sorted = sortMiddleware(all);
  const members = new Set(phaseList(all, phase).map((entry) => entry.name));
  const byName = new Map(all.map((entry) => [entry.name, entry]));
  const queue = names.filter((name) => members.has(name)).map((name) => byName.get(name) as IMiddlewareEntry);
  if (queue.length !== members.size) return new Map();
  const sequence = sorted.map((entry) => (members.has(entry.name) ? (queue.shift() as IMiddlewareEntry) : entry));
  return renumber(sequence);
};

/** Moves one middleware up (-1) or down (+1) in its phase list. */
export const moveInPhase = (all: readonly IMiddlewareEntry[], phase: MiddlewarePhase, name: string, delta: -1 | 1): MiddlewareChanges => {
  const names = phaseList(all, phase).map((entry) => entry.name);
  const from = names.indexOf(name);
  const to = from + delta;
  if (from < 0 || to < 0 || to >= names.length) return new Map();
  [names[from], names[to]] = [names[to], names[from]];
  return reorderPhase(all, phase, names);
};

/** Moves a middleware from one phase to another (it leaves `from`; a middleware always keeps one phase). */
export const moveToPhase = (entry: IMiddlewareEntry, from: MiddlewarePhase, to: MiddlewarePhase): MiddlewareChanges => {
  const phases = [...new Set([...entry.phases.filter((phase) => phase !== from), to])];
  return new Map([[entry.name, { ...settingsOf(entry), phases }]]);
};

/** Adds a phase to a middleware; it lands where its order puts it. */
export const addToPhase = (entry: IMiddlewareEntry, phase: MiddlewarePhase): MiddlewareChanges =>
  entry.phases.includes(phase) ? new Map() : new Map([[entry.name, { ...settingsOf(entry), phases: [...entry.phases, phase] }]]);

/**
 * The batch ops of the changes: each file is read from its current text, so fields this screen does not edit stay;
 * the written file has only the fields the builder takes (old match keys are never written back).
 */
export const middlewareOps = (changes: MiddlewareChanges, snapshot: ReadonlyMap<string, string>): IWorkspaceChangeOp[] =>
  [...changes.entries()].map(([name, next]) => {
    const path = middlewareSettingsFile(name);
    const current = parseMiddlewareSettings(snapshot.get(path));
    return { op: "put", path, content: serializeSettings({ ...current, ...next }) };
  });

/**
 * A function's list shows only the middleware that match it. Its new sequence goes into the full phase list: the
 * shown names take the places shown names held, the hidden ones stay where they are.
 */
export const mergeShown = (full: readonly string[], shown: readonly string[]): string[] => {
  const visible = new Set(shown);
  const queue = [...shown];
  return full.map((name) => (visible.has(name) ? (queue.shift() as string) : name));
};

/**
 * A new middleware made from a function's settings: its code and settings in one batch, last in the run order, and
 * picked for this function only (other functions are not changed until someone picks them).
 */
export const newMiddlewareOps = (name: string, phase: MiddlewarePhase, functionId: string, all: readonly IMiddlewareEntry[]): IWorkspaceChangeOp[] => {
  const order = all.length ? Math.max(...all.map((entry) => entry.order)) + ORDER_STEP : ORDER_STEP;
  const settings: IMiddlewareSettings = { order, phases: [phase], match: { functions: { include: [functionId] } } };
  return [
    { op: "put", path: middlewareFile(name), content: middlewareTemplate(name, [phase]) },
    { op: "put", path: middlewareSettingsFile(name), content: serializeSettings(settings) },
  ];
};
