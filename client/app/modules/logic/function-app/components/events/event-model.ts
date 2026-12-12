import type { EventStatus, IEventItem, IEventStep } from "@/modules/logic/function-app/types/events.types";

/** List and timeline rules of the EVENTS panel. No React here. */

export const EVENT_STATUSES: readonly EventStatus[] = ["failed", "retrying", "running", "queued", "done"];

/** Pill colors (features.css `.wbx-pill[data-kind]`). */
export const STATUS_PILL: Readonly<Record<EventStatus, string>> = {
  done: "ok",
  failed: "failed",
  retrying: "warn",
  running: "running",
  queued: "info",
};

export const statusKey = (status: EventStatus) => `EVENTS.STATUS_${status.toUpperCase()}`;

const SOURCE_KEYS: Readonly<Record<string, string>> = {
  action: "EVENTS.SOURCE_ACTION",
  send: "EVENTS.SOURCE_SEND",
  queue: "EVENTS.SOURCE_QUEUE",
  schedule: "EVENTS.SOURCE_SCHEDULE",
};

/** Text key of what sent the event; unknown types read as "unreadable item". */
export const sourceKey = (type: string) => SOURCE_KEYS[type] ?? "EVENTS.SOURCE_UNKNOWN";

/** Run again and Delete are offered only for failed events. */
export const canActOn = (event: Pick<IEventItem, "status">) => event.status === "failed";

const STEP_KEYS: Readonly<Record<IEventStep["kind"], string>> = {
  received: "EVENTS.STEP_RECEIVED",
  try: "EVENTS.STEP_TRY",
  "retry-scheduled": "EVENTS.STEP_RETRY",
  failed: "EVENTS.STEP_FAILED",
  replayed: "EVENTS.STEP_REPLAYED",
};

export const stepKey = (step: IEventStep) => STEP_KEYS[step.kind];

/** Who ran a replayed event again: "you" when the service says it was the signed-in user, else "a team member". */
export const replayWhoKey = (step: Pick<IEventStep, "byCaller">) => (step.byCaller ? "DASHBOARD.WHO_YOU" : "DASHBOARD.WHO_TEAM_MEMBER");

const REASON_KEYS: Readonly<Record<string, string>> = {
  "max-tries": "EVENTS.REASON_MAX_TRIES",
  poison: "EVENTS.REASON_POISON",
  "unknown-function": "EVENTS.REASON_UNKNOWN_FUNCTION",
  "function-paused": "EVENTS.REASON_FUNCTION_PAUSED",
  stuck: "EVENTS.REASON_STUCK",
};

export const reasonKey = (reason: string | undefined) => (reason ? (REASON_KEYS[reason] ?? "EVENTS.REASON_OTHER") : "EVENTS.REASON_OTHER");
