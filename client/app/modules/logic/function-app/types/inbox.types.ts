/** The Inbox of the project: what waits, retries, is parked or lost. Mirrors `InboxOverview` of the blocks-functions user API. */

export type InboxCountName = "queued" | "retrying" | "parked" | "failed" | "deadSends" | "scheduled";

/** One count; `atLeast` when it is capped (1000) or read from a sample, so it shows as "1000+". */
export interface IInboxCount {
  count: number;
  atLeast: boolean;
}

/** One item that waits or retries (never its input). */
export interface IInboxItemRow {
  eventId: string;
  functionId: string;
  /** `action`, `send`, `queue`, `schedule`; empty when unknown. */
  type: string;
  /** queued: ready for a free instance; scheduled: waits for its time; backoff: waits for the next try; running: tried now. */
  state: "queued" | "scheduled" | "backoff" | "running";
  /** 1 = first run. */
  tryNumber: number;
  /** ISO. */
  since: string;
  dueAt?: string;
}

/** One item held for a paused function. */
export interface IInboxParkedRow {
  eventId: string;
  functionId: string;
  type: string;
  since: string;
  /** ISO: after this it fails for good. */
  expiresAt: string;
}

/** One send that could not be delivered. */
export interface IInboxDeadSendRow {
  id: string;
  kind: "workflow" | "function";
  /** The workflow action name or the function id. */
  target: string;
  fromFunctionId: string;
  failedAt: string;
  reason: "refused" | "too-many-tries" | "other";
}

export interface IInboxOverview {
  at: string;
  functionId?: string;
  counts: Record<InboxCountName, IInboxCount>;
  /** ISO: since when the oldest ready item waits. */
  oldestQueuedAt?: string;
  /** Minutes a background run may take. */
  windowMinutes: number;
  maxTries: number;
  parkedKeepHours: number;
  waiting: IInboxItemRow[];
  retrying: IInboxItemRow[];
  parked: IInboxParkedRow[];
  deadSends: IInboxDeadSendRow[];
}

/** Which list the Events tab shows under the summary. `failed` is the existing events list. */
export type InboxView = "waiting" | "retrying" | "parked" | "failed" | "dead-sends";
