import { tStatic } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { errorHelp } from "@/modules/logic/function-app/constants/guide-errors";
import type { IFunctionRun, IFunctionRunLog } from "@/modules/logic/function-app/types/function-app.types";

/** What the Runs list shows, and the rules for turning the run history rows into list rows. No React here. */

/** Runs are stored when they end, so a run is either done or failed. */
export type RunStatus = "succeeded" | "failed";
export type RunFilter = "all" | "failed";

export interface IRunRow {
  /** The request id: one row per run. */
  key: string;
  requestId: string;
  functionId: string;
  status: RunStatus;
  trigger: string;
  endedAt: string;
  durationMs: number;
  /** Width of the duration bar, 4..100 (relative to the slowest run listed). */
  durationPercent: number;
  errorCode: string | null;
  httpStatus: number | null;
  coldStart: boolean;
  /** Background runs: the event this try belongs to. */
  eventId: string | null;
}

export const statusOf = (run: Pick<IFunctionRun, "status">): RunStatus => (run.status === "ok" ? "succeeded" : "failed");

/** Rows for the list: only run rows, newest first, the same run twice once, bars scaled to the slowest. */
export const toRunRows = (runs: readonly Omit<IFunctionRun, "logs">[]): IRunRow[] => {
  const unique = new Map<string, Omit<IFunctionRun, "logs">>();
  runs.filter((run) => run.kind === "run").forEach((run) => unique.set(run.requestId, run));
  const sorted = [...unique.values()].sort((a, b) => Date.parse(b.at) - Date.parse(a.at));
  const slowest = Math.max(1, ...sorted.map((run) => run.durationMs));
  return sorted.map((run) => ({
    key: run.requestId,
    requestId: run.requestId,
    functionId: run.functionId,
    status: statusOf(run),
    trigger: run.trigger,
    endedAt: run.at,
    durationMs: run.durationMs,
    durationPercent: Math.min(100, Math.max(4, Math.round((run.durationMs / slowest) * 100))),
    errorCode: run.errorCode ?? null,
    httpStatus: run.httpStatus ?? null,
    coldStart: run.coldStart,
    eventId: run.eventId ?? null,
  }));
};

export const filterRuns = (rows: readonly IRunRow[], filter: RunFilter): IRunRow[] =>
  filter === "failed" ? rows.filter((row) => row.status === "failed") : [...rows];

/** How the filter goes to the server: Failed is filtered there (`status=error`). */
export const statusParam = (filter: RunFilter) => (filter === "failed" ? "error" : undefined);

/** The page cursor for the next (older) page: the time of the last run shown, or none when the page was not full. */
export const nextCursor = (runs: readonly Pick<IFunctionRun, "at">[], pageSize: number): string | undefined =>
  runs.length >= pageSize ? runs.at(-1)?.at : undefined;

/** Translation keys of the plain names of the trigger kinds. */
const TRIGGER_KEYS: Readonly<Record<string, string>> = {
  http: "RUNS_PANEL.TRIGGER_HTTP",
  action: "RUNS_PANEL.TRIGGER_ACTION",
  queue: "RUNS_PANEL.TRIGGER_QUEUE",
  schedule: "RUNS_PANEL.TRIGGER_SCHEDULE",
  websocket: "RUNS_PANEL.TRIGGER_WEBSOCKET",
};

/** The plain name of a trigger kind in the shown language; an unknown kind is shown as it is. */
export const triggerName = (trigger: string) => (TRIGGER_KEYS[trigger] ? tStatic(FUNCTION_APP_MODULE, TRIGGER_KEYS[trigger]) : trigger);

/** Every stored error of a run (the run row and the late error rows). */
export const errorsOf = (rows: readonly IFunctionRun[]) => rows.flatMap((row) => row.errors ?? []);

/** Every stored log line of a run, oldest first. */
export const linesOf = (rows: readonly IFunctionRun[]): IFunctionRunLog[] =>
  rows.flatMap((row) => row.logs ?? []).sort((a, b) => Date.parse(a.at) - Date.parse(b.at));

/** Log lines that did not fit the buffer of the run, over all its rows. */
export const droppedOf = (rows: readonly IFunctionRun[]) => rows.reduce((sum, row) => sum + (row.logsDropped ?? 0), 0);

/** The sentence under "Failed 6 min ago": the first error, else the first error line logged, else the code's plain meaning. */
export const plainSentence = (errorCode: string | null, rows: readonly IFunctionRun[]) => {
  const error = errorsOf(rows).find((item) => item.message.trim() !== "");
  if (error) return error.message.trim();
  const logged = linesOf(rows).find((line) => line.level === "error" && line.message.trim() !== "");
  if (logged) return logged.message.trim();
  return errorHelp(errorCode).plain;
};

const lineText = (line: IFunctionRunLog) => `${line.message} ${line.data === undefined ? "" : JSON.stringify(line.data)}`;

/** Text to look for `file:line` in: stacks and error lines first, then every other line (stack traces are often logged as info). */
export const locationSource = (rows: readonly IFunctionRun[]): string[] => {
  const lines = linesOf(rows);
  const stacks = errorsOf(rows).map((error) => `${error.message} ${error.stack ?? ""}`);
  return [...stacks, ...lines.filter((line) => line.level === "error").map(lineText), ...lines.filter((line) => line.level !== "error").map(lineText)];
};
