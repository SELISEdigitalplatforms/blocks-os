/** Request and answer shapes of the editor endpoints: filtered runs, log lines and the batch of workspace changes. */

export interface IRunFilters {
  functionId?: string | null;
  /** `ok` or `error`; empty = all. */
  outcome?: string;
  trigger?: string;
  from?: string;
  to?: string;
}

export interface ILogFilters {
  functionId?: string | null;
  level?: "info" | "warn" | "error";
  from?: string;
  to?: string;
}

/** One change of a batch: `put` (path, content), `delete` (path) or `move` (path, to). */
export interface IWorkspaceChangeOp {
  op: "put" | "delete" | "move";
  path: string;
  content?: string;
  to?: string;
}

export interface IWorkspaceChangesResult {
  version: number;
  /** On-save findings of the put files: `where` may carry `file:line`. */
  findings: { code: string; where: string; message: string; fix: string }[];
}

/** `GET` of the log lines (all runs, newest first), under `api.logic`. */
export const MONITOR_LOGS_PATH = "/functionapp/monitor/logs";
