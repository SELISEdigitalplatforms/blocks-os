/** The app log of the Functions app: log lines, call lines and app lines of every function and pod (kept 24 hours). */
export type AppLogKind = "log" | "call" | "app";
export type AppLogLevel = "info" | "warn" | "error";

/** One line as the history read and the live stream give it. */
export interface IAppLogLine {
  id: string;
  /** ISO time. */
  at: string;
  kind: AppLogKind;
  level: AppLogLevel;
  /** Empty on app lines. */
  functionId: string;
  pod: string;
  requestId?: string;
  message: string;
  data?: unknown;
  /** A normal service event (e.g. a health check failing while the app starts or sleeps): shown muted. */
  muted?: boolean;
}

export interface IAppLogPage {
  lines: IAppLogLine[];
  /** Cursor for the older page; absent at the end. */
  next?: string;
}

/** What the viewer asked for. Empty text = no filter. */
export interface IAppLogFilter {
  functionId: string;
  level: AppLogLevel | "";
  kind: AppLogKind | "";
  q: string;
}

/** Query of the history read. */
export interface IAppLogQuery extends Partial<IAppLogFilter> {
  from?: string;
  to?: string;
  before?: string;
  limit?: number;
}

/** The facts of a `call` line (`data` of the line). */
export interface IAppLogCall {
  method: string;
  path: string;
  status: number;
  durationMs: number;
  coldStart: boolean;
}
