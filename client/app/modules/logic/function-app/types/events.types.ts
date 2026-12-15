/** Where a background event is now. */
export type EventStatus = "queued" | "running" | "done" | "retrying" | "failed";

/** One background event (an Action, a send, a queue item or a schedule fire) over all its tries. Never its input. */
export interface IEventItem {
  eventId: string;
  /** Empty when the item could not be read. */
  functionId: string;
  /** `action` (from Blocks), `send`, `queue`, `schedule`; empty when unknown. */
  type: string;
  /** The Action's name (Actions from Blocks only). */
  action?: string;
  status: EventStatus;
  tries: number;
  /** ISO times. */
  firstAt: string;
  lastAt: string;
  /** Request id of the last try: opens it in Runs. */
  lastRequestId?: string;
  /** Failed events only. */
  reason?: string;
  errorCode?: string;
  replayable?: boolean;
}

/** In-flight items now. */
export interface IEventCounts {
  queued: number;
  running: number;
  delayed: number;
  waiting: number;
}

/** One page of events, newest activity first. */
export interface IEventPage {
  items: IEventItem[];
  total: number;
  page: number;
  size: number;
  /** Failed events of the last `keepDays` days. */
  failed: number;
  counts: IEventCounts;
  keepDays: number;
}

/** One step of an event's timeline. */
export interface IEventStep {
  kind: "received" | "try" | "retry-scheduled" | "failed" | "replayed";
  at: string;
  attempt?: number;
  status?: "ok" | "error";
  durationMs?: number;
  errorCode?: string;
  requestId?: string;
  reason?: string;
  message?: string;
  /** replayed: true when the signed-in user made the replay (the service never sends user ids). */
  byCaller?: boolean;
}

/** One event with its steps, oldest first. */
export interface IEventTimeline {
  event: IEventItem;
  size?: number;
  idempotencyKey?: string;
  /** Who sent an Action: no user id; `byCaller` is true when the signed-in user sent it. */
  sender?: { isAuthenticated: boolean; impersonated: boolean; byCaller: boolean };
  steps: IEventStep[];
}

/** Filters of the Events list. Empty = all. */
export interface IEventFilter {
  status: EventStatus | "";
  functionId: string;
}
