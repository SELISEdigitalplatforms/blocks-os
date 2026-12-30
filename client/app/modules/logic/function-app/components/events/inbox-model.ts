import type { IInboxCount, IInboxOverview, InboxCountName, InboxView } from "@/modules/logic/function-app/types/inbox.types";

/** Rules of the Events summary and lists. No React here. */

/** The tiles of the summary, in order, and the list each one opens. */
export const INBOX_TILES: readonly { view: InboxView; count: InboxCountName; key: string }[] = [
  { view: "waiting", count: "queued", key: "WAITING" },
  { view: "retrying", count: "retrying", key: "RETRYING" },
  { view: "parked", count: "parked", key: "PARKED" },
  { view: "failed", count: "failed", key: "FAILED" },
  { view: "dead-sends", count: "deadSends", key: "DEAD_SENDS" },
];

/** "12", or "1000+" when the number is capped or only a lower bound. */
export const countText = (count: IInboxCount | undefined): string => {
  if (!count) return "–";
  return count.atLeast ? `${count.count}+` : String(count.count);
};

const SECOND = 1000;
const MINUTE = 60 * SECOND;
const HOUR = 60 * MINUTE;
const DAY = 24 * HOUR;

/** Age in the biggest whole unit: text key and value. */
export const ageParts = (ms: number): { key: string; value: number } => {
  const age = Math.max(0, ms);
  if (age < MINUTE) return { key: "INBOX.AGE_SECONDS", value: Math.floor(age / SECOND) };
  if (age < HOUR) return { key: "INBOX.AGE_MINUTES", value: Math.floor(age / MINUTE) };
  if (age < DAY) return { key: "INBOX.AGE_HOURS", value: Math.floor(age / HOUR) };
  return { key: "INBOX.AGE_DAYS", value: Math.floor(age / DAY) };
};

/** Milliseconds the oldest ready item had waited when the service read it (its own clock, so no client clock skew); none when nothing waits or the times cannot be read. */
export const oldestAgeMs = (overview: Pick<IInboxOverview, "oldestQueuedAt" | "at"> | undefined): number | null => {
  const since = overview?.oldestQueuedAt ? new Date(overview.oldestQueuedAt).getTime() : Number.NaN;
  const read = overview ? new Date(overview.at).getTime() : Number.NaN;
  return Number.isNaN(since) || Number.isNaN(read) ? null : Math.max(0, read - since);
};

export const GROWTH = { SAMPLES: 5, MIN_RISE: 10 } as const;

/** Waiting keeps growing: the last samples never fell and rose by at least MIN_RISE. */
export const isGrowing = (samples: readonly number[]): boolean => {
  if (samples.length < GROWTH.SAMPLES) return false;
  const last = samples.slice(-GROWTH.SAMPLES);
  const steady = last.every((value, index) => index === 0 || value >= last[index - 1]);
  return steady && last[last.length - 1] - last[0] >= GROWTH.MIN_RISE;
};

export type InboxNotice = "none" | "slow" | "growing";

/** What to warn about: the oldest ready item waited longer than the background window, or the waiting count keeps growing. */
export const noticeOf = (overview: IInboxOverview | undefined, ageMs: number | null, growing: boolean): InboxNotice => {
  if (!overview) return "none";
  if (ageMs !== null && overview.windowMinutes > 0 && ageMs > overview.windowMinutes * MINUTE) return "slow";
  return growing ? "growing" : "none";
};

/** Text key of the plain reason a send could not be delivered. */
const DEAD_REASON_KEYS: Readonly<Record<string, string>> = {
  refused: "INBOX.DEAD_REASON_REFUSED",
  "too-many-tries": "INBOX.DEAD_REASON_TOO_MANY_TRIES",
};

export const deadReasonKey = (reason: string) => DEAD_REASON_KEYS[reason] ?? "INBOX.DEAD_REASON_OTHER";

export const viewKey = (view: InboxView) => view.replaceAll("-", "_").toUpperCase();
