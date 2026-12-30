import type { IAppLogCall, IAppLogFilter, IAppLogLine } from "@/modules/logic/function-app/types/app-log.types";
import type { IAuditEvent, IPodEvent } from "@/modules/logic/function-app/types/function-app.types";
import { auditWho, podEventText } from "@/modules/logic/function-app/utils/instance-label";

/** Rows the panel keeps in memory; older ones leave first. */
export const MAX_APP_LOG_ROWS = 2_000;
export const HOUR_MS = 60 * 60 * 1000;
/** The service keeps and reads at most this much. */
export const DAY_MS = 24 * HOUR_MS;

export const NO_FILTER: IAppLogFilter = { functionId: "", level: "", kind: "", q: "" };

/** The same line from the history and from the stream has different ids; time, pod, request and text tell it is one. */
const fingerprint = (line: IAppLogLine) => `${line.at}|${line.pod}|${line.kind}|${line.requestId ?? ""}|${line.message}`;

const byTime = (a: IAppLogLine, b: IAppLogLine) => (a.at === b.at ? a.id.localeCompare(b.id) : a.at.localeCompare(b.at));

/** Adds lines to the list (oldest first): no double lines, at most `max` rows (the oldest go first). */
export const mergeLines = (current: readonly IAppLogLine[], incoming: readonly IAppLogLine[], max = MAX_APP_LOG_ROWS): IAppLogLine[] => {
  if (incoming.length === 0) return current as IAppLogLine[];
  const seen = new Set(current.map(fingerprint));
  const added = incoming.filter((line) => {
    const key = fingerprint(line);
    if (seen.has(key)) return false;
    seen.add(key);
    return true;
  });
  if (added.length === 0) return current as IAppLogLine[];
  return [...current, ...added].sort(byTime).slice(-max);
};

/** True when a live line fits the viewer's filter (the history read filters on the server; the stream only by function and level). */
export const matchesFilter = (line: IAppLogLine, filter: IAppLogFilter): boolean => {
  if (filter.functionId && line.functionId !== filter.functionId) return false;
  if (filter.level && line.level !== filter.level) return false;
  if (filter.kind && line.kind !== filter.kind) return false;
  return !filter.q || line.message.toLowerCase().includes(filter.q.toLowerCase());
};

/** The facts of a call line, or null when the line is not a call line or its data is not as expected. */
export const callOf = (line: IAppLogLine): IAppLogCall | null => {
  if (line.kind !== "call" || typeof line.data !== "object" || line.data === null) return null;
  const { method, path, status, durationMs, coldStart } = line.data as Partial<IAppLogCall>;
  if (typeof method !== "string" || typeof path !== "string" || typeof status !== "number") return null;
  return { method, path, status, durationMs: typeof durationMs === "number" ? durationMs : 0, coldStart: coldStart === true };
};

/** One line from the stream (`log` event data) as an object, or null when it is not a log line. */
export const parseLiveLine = (data: string): IAppLogLine | null => {
  try {
    const value = JSON.parse(data) as Partial<IAppLogLine> | null;
    const valid = value && typeof value.id === "string" && typeof value.at === "string" && typeof value.message === "string" && typeof value.kind === "string";
    return valid ? (value as IAppLogLine) : null;
  } catch {
    return null;
  }
};

export const isFiltered = (filter: IAppLogFilter): boolean => Object.values(filter).some((value) => value !== "");

/** Service event names in plain words where the name is technical. */
const PLAIN_EVENT_NAMES: Readonly<Record<string, string>> = { "runtime.bootstrap": "runtime started" };

/** "deploy.succeeded" → "deploy succeeded" (service event names, shown as they are named). */
const eventName = (type: string) => PLAIN_EVENT_NAMES[type] ?? type.replaceAll(/[._-]+/g, " ").trim();

const serviceEventText = (event: IAuditEvent) => {
  const who = auditWho(event);
  return who ? `${eventName(event.type)} (${who})` : eventName(event.type);
};

const WARN_POD_EVENTS = new Set(["oom-killed", "restart", "evicted", "image-pull-error", "probe-failed"]);

/**
 * The service's pod events and audit entries (woke up, went to sleep, deploys, pause and resume) as `app` lines of
 * the log view, from `since` on. Normal pod events are muted; failed deploys and warning pod events are warnings.
 */
export const serviceLinesOf = (podEvents: readonly IPodEvent[], audit: readonly IAuditEvent[], since: string): IAppLogLine[] => [
  ...podEvents.map(
    (event): IAppLogLine => ({
      id: `pod-event:${event.id}`,
      at: event.at,
      kind: "app",
      level: WARN_POD_EVENTS.has(event.kind) && !event.normal ? "warn" : "info",
      functionId: "",
      pod: event.pod ?? "",
      message: event.count > 1 ? `${podEventText(event)} (x${event.count})` : podEventText(event),
      ...(event.normal ? { muted: true } : {}),
    }),
  ),
  ...audit
    .filter((event) => event.source === "service")
    .map(
      (event): IAppLogLine => ({
        id: `audit:${event.id}`,
        at: event.at,
        kind: "app",
        level: event.type.endsWith(".failed") ? "warn" : "info",
        functionId: "",
        pod: "",
        message: serviceEventText(event),
      }),
    ),
].filter((line) => line.at >= since);
