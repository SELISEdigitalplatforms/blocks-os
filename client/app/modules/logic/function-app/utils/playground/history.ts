import { storableDraft, type IRequestDraft } from "@/modules/logic/function-app/utils/playground/model";

/** My last calls, per user and project, in this browser only. No token and no sign-in header is ever kept. */
export interface IHistoryEntry {
  id: string;
  at: number;
  /** The request as sent (token and sign-in headers removed). */
  request: IRequestDraft;
  /** HTTP status, or 0 when nothing came back. */
  status: number;
  /** "Done", "Closed", "Failed": the result of a non-HTTP run. */
  label: string;
  durationMs: number;
}

export const MAX_HISTORY = 50;
export const HISTORY_DAYS = 30;
const DAY_MS = 24 * 60 * 60 * 1000;

const storageKey = (tenantKey: string, userId: string | null) => `fn-playground-history2:${tenantKey}:${userId ?? "anonymous"}`;

const isEntry = (value: unknown): value is IHistoryEntry => {
  const entry = value as IHistoryEntry;
  return typeof value === "object" && value !== null && typeof entry.id === "string" && typeof entry.at === "number" && typeof entry.request === "object" && entry.request !== null;
};

/** Entries newer than 30 days, newest first. */
const fresh = (entries: readonly IHistoryEntry[], now: number) => entries.filter((entry) => now - entry.at < HISTORY_DAYS * DAY_MS).slice(0, MAX_HISTORY);

/** The saved list; storage that is missing, blocked or broken gives an empty list. */
export const loadHistory = (tenantKey: string, userId: string | null, now = Date.now()): IHistoryEntry[] => {
  try {
    const parsed: unknown = JSON.parse(globalThis.localStorage.getItem(storageKey(tenantKey, userId)) ?? "[]");
    return Array.isArray(parsed) ? fresh(parsed.filter(isEntry), now) : [];
  } catch {
    return [];
  }
};

/** Keeps the list; a full or blocked storage is ignored. */
export const saveHistory = (tenantKey: string, userId: string | null, entries: readonly IHistoryEntry[]) => {
  try {
    globalThis.localStorage.setItem(storageKey(tenantKey, userId), JSON.stringify(entries.slice(0, MAX_HISTORY)));
  } catch {
    // Not saved; the list still works for this visit.
  }
};

/** The new entry first, its request stripped of any sign-in data; old and extra entries dropped. */
export const addHistory = (entries: readonly IHistoryEntry[], entry: IHistoryEntry, now = Date.now()): IHistoryEntry[] =>
  fresh([{ ...entry, request: storableDraft(entry.request) }, ...entries.filter((item) => item.id !== entry.id)], now);

/** Entries whose address, function or name holds the search text. */
export const searchHistory = (entries: readonly IHistoryEntry[], search: string) => {
  const text = search.trim().toLowerCase();
  if (!text) return [...entries];
  return entries.filter((entry) =>
    [entry.request.path, entry.request.functionId ?? "", entry.request.name, entry.request.actionName ?? ""].some((value) => value.toLowerCase().includes(text)),
  );
};

export type HistoryDay = "today" | "yesterday" | "older";

/** Today / Yesterday / Older, by the viewer's local date. */
export const dayOf = (at: number, now = Date.now()): HistoryDay => {
  const start = new Date(now);
  start.setHours(0, 0, 0, 0);
  if (at >= start.getTime()) return "today";
  if (at >= start.getTime() - DAY_MS) return "yesterday";
  return "older";
};
