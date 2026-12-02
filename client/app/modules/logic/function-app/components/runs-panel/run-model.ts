import { errorHelp } from "@/modules/logic/function-app/constants/guide-errors";
import type { IRunLogLine, IRunRecord } from "@/modules/logic/function-app/types/function-app.types";

/** What the Runs list shows, and the rules for turning the service's run records into rows. No React here. */

export type RunStatus = "succeeded" | "failed" | "running";
export type RunFilter = "all" | "failed" | "running";

export interface IRunRow {
  /** Unique in the list: the request id plus the pod that reported it. */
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
}

const RUNNING_OUTCOMES = new Set(["running", "started", "in-progress"]);

export const statusOf = (run: Pick<IRunRecord, "outcome">): RunStatus => {
  if (run.outcome === "ok") return "succeeded";
  return RUNNING_OUTCOMES.has(run.outcome) ? "running" : "failed";
};

/** Rows for the list: newest first, the same run reported twice (two pods) once, bars scaled to the slowest. */
export const toRunRows = (runs: readonly IRunRecord[]): IRunRow[] => {
  const unique = new Map<string, IRunRecord>();
  runs.forEach((run) => unique.set(`${run.requestId}|${run.podName}`, run));
  const sorted = [...unique.entries()].sort(([, a], [, b]) => Date.parse(b.endedAt) - Date.parse(a.endedAt));
  const slowest = Math.max(1, ...sorted.map(([, run]) => run.durationMs));
  return sorted.map(([key, run]) => ({
    key,
    requestId: run.requestId,
    functionId: run.functionId,
    status: statusOf(run),
    trigger: run.trigger,
    endedAt: run.endedAt,
    durationMs: run.durationMs,
    durationPercent: Math.min(100, Math.max(4, Math.round((run.durationMs / slowest) * 100))),
    errorCode: run.errorCode ?? null,
    httpStatus: run.httpStatus ?? null,
    coldStart: run.coldStart,
  }));
};

export const filterRuns = (rows: readonly IRunRow[], filter: RunFilter): IRunRow[] => {
  if (filter === "all") return [...rows];
  const wanted: RunStatus = filter === "failed" ? "failed" : "running";
  return rows.filter((row) => row.status === wanted);
};

/** How the filter goes to the server: `outcome` is sent for Failed (the server filters), Running is filtered here. */
export const outcomeParam = (filter: RunFilter) => (filter === "failed" ? "error" : undefined);

/** Plain names for the trigger kinds. */
const TRIGGER_NAMES: Readonly<Record<string, string>> = {
  http: "Web request",
  action: "Blocks action",
  queue: "Background job",
  schedule: "Schedule",
  websocket: "Live connection",
};

export const triggerName = (trigger: string) => TRIGGER_NAMES[trigger] ?? trigger;

/** The sentence under "Failed 6 min ago": the first error line the run logged, else the code's plain meaning. */
export const plainSentence = (errorCode: string | null, logs: readonly IRunLogLine[]) => {
  const logged = logs.find((line) => line.level === "error" && line.message.trim() !== "");
  if (logged) return logged.message.trim();
  return errorHelp(errorCode).plain;
};

/** Text to look for `file:line` in: the error lines first, then every other line (stack traces are often logged as info). */
export const locationSource = (logs: readonly IRunLogLine[]): string[] => {
  const errors = logs.filter((line) => line.level === "error");
  const rest = logs.filter((line) => line.level !== "error");
  return [...errors, ...rest].map((line) => `${line.message} ${line.dataJson ?? ""}`);
};
