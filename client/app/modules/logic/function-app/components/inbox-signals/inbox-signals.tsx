import { Clock, Inbox } from "lucide-react";
import { useQuery } from "@tanstack/react-query";
import { useT } from "@seliseblocks/genesis-os";
import { openEvents } from "@/modules/logic/function-app/components/events/events-store";
import { ActivityBadge } from "@/modules/logic/function-app/components/workbench/parts/activity-badge";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { inboxQuery } from "@/modules/logic/function-app/hooks/use-inbox";
import type { IInboxCount, IInboxOverview, InboxCountName, InboxView } from "@/modules/logic/function-app/types/inbox.types";

/** The project's background events in two numbers: those that need a person, and those waiting to run. */
export interface IInboxSignals {
  /** Failed + parked + dead sends. */
  needYou: number;
  waiting: number;
  /** A count was capped by the service (shows as "N+"). */
  needYouAtLeast: boolean;
  waitingAtLeast: boolean;
  /** Where "need you" points: the first list with items (failed, then parked, then dead sends). */
  firstView: InboxView;
}

const NEED_YOU: ReadonlyArray<{ name: "failed" | "parked" | "deadSends"; view: InboxView }> = [
  { name: "failed", view: "failed" },
  { name: "parked", view: "parked" },
  { name: "deadSends", view: "dead-sends" },
];

/** The numbers of an Inbox answer. */
export const signalsOf = (overview: IInboxOverview): IInboxSignals => {
  // An older service may leave a count out: it counts as 0.
  const all: Partial<Record<InboxCountName, IInboxCount>> = overview.counts;
  const counts = NEED_YOU.map((item) => all[item.name]);
  const first = NEED_YOU.find((item) => (all[item.name]?.count ?? 0) > 0);
  return {
    needYou: counts.reduce((sum, count) => sum + (count?.count ?? 0), 0),
    needYouAtLeast: counts.some((count) => count?.atLeast),
    waiting: all.queued?.count ?? 0,
    waitingAtLeast: !!all.queued?.atLeast,
    firstView: first?.view ?? "failed",
  };
};

/**
 * The project's Inbox numbers, from the same polled answer the Events tab reads (one request every 10 s, none while the
 * browser tab is hidden). Null while loading, without the right to read them, or when the service does not answer: then
 * the badge and the status bar show nothing rather than a wrong 0.
 */
export const useInboxSignals = (): IInboxSignals | null => {
  const { data, isError } = useQuery(inboxQuery(""));
  if (isError || !data) return null;
  return signalsOf(data);
};

const shown = (count: number, atLeast: boolean) => (atLeast ? `${count}+` : String(count));

/** The number on the Events icon: events that need a person. */
export const EventsBadge = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const signals = useInboxSignals();
  const count = signals?.needYou ?? 0;
  return <ActivityBadge count={count} tone="error" label={t("WORKBENCH.EVENTS_NEED_YOU", { count, shown: shown(count, !!signals?.needYouAtLeast) })} />;
};

/** "3 events need you" in the status bar; opens the Events tab on the first list that has them. */
export const EventsStatusItem = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const signals = useInboxSignals();
  if (!signals || signals.needYou <= 0) return null;
  const label = t("WORKBENCH.EVENTS_NEED_YOU", { count: signals.needYou, shown: shown(signals.needYou, signals.needYouAtLeast) });
  return (
    <button type="button" className="wb-status-item" data-tone="warn" title={label} onClick={() => openEvents({ view: signals.firstView })}>
      <Inbox className="h-3 w-3" aria-hidden="true" />
      <span className="wb-status-text">{label}</span>
    </button>
  );
};

/** "12 waiting" in the status bar; opens the Events tab on Waiting. */
export const WaitingStatusItem = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const signals = useInboxSignals();
  if (!signals || signals.waiting <= 0) return null;
  const label = t("WORKBENCH.EVENTS_WAITING", { shown: shown(signals.waiting, signals.waitingAtLeast) });
  return (
    <button type="button" className="wb-status-item" data-priority="low" title={label} onClick={() => openEvents({ view: "waiting" })}>
      <Clock className="h-3 w-3" aria-hidden="true" />
      <span className="wb-status-text">{label}</span>
    </button>
  );
};
