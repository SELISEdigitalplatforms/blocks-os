import { useT } from "@seliseblocks/genesis-os";
import { ageParts, countText, INBOX_TILES, noticeOf, oldestAgeMs, viewKey } from "@/modules/logic/function-app/components/events/inbox-model";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import type { useInbox } from "@/modules/logic/function-app/hooks/use-inbox";
import type { InboxView } from "@/modules/logic/function-app/types/inbox.types";

export type InboxState = ReturnType<typeof useInbox>;

const PROBLEM_KEYS = { denied: "INBOX.READ_DENIED", unavailable: "INBOX.UNAVAILABLE" } as const;

/** Tiles that call for a look when they are not 0. */
const ATTENTION: Readonly<Partial<Record<InboxView, string>>> = { failed: "bad", "dead-sends": "bad", parked: "warn", retrying: "warn" };

/** Text of an age ("4 min"). */
export const useAgeText = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (ms: number) => {
    const { key, value } = ageParts(ms);
    return t(key, { value });
  };
};

interface IInboxSummaryProps {
  inbox: InboxState;
  view: InboxView;
  onView: (view: InboxView) => void;
  keepDays: number;
}

/**
 * Top row of the EVENTS tab: Waiting, Retrying, Parked, Failed and Dead sends for the project (or the chosen function),
 * the age of the oldest waiting item, and a notice when waiting is slow or keeps growing. Each tile opens its list; the
 * help line says what the shown state means.
 */
export const InboxSummary = ({ inbox, view, onView, keepDays }: Readonly<IInboxSummaryProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const ageText = useAgeText();
  const { data: overview, problem } = inbox;
  const age = oldestAgeMs(overview);
  const notice = noticeOf(overview, age, inbox.growing);
  const shown = (count: Parameters<typeof countText>[0]) => (inbox.isLoading ? "…" : countText(count));
  return (
    <section className="wbx-inbox" aria-label={t("INBOX.TITLE")}>
      <div className="wbx-inbox-tiles">
        {INBOX_TILES.map((tile) => {
          const count = overview?.counts[tile.count];
          return (
            <button
              key={tile.view}
              type="button"
              className="wbx-inbox-tile"
              aria-pressed={view === tile.view}
              data-attention={count && count.count > 0 ? ATTENTION[tile.view] : undefined}
              onClick={() => onView(tile.view)}
            >
              <span className="wbx-inbox-count">{shown(count)}</span>{" "}
              <span>{t(`INBOX.TILE_${tile.key}`)}</span>
            </button>
          );
        })}
        {overview && (
          <span className="wbx-inbox-oldest">{age === null ? t("INBOX.OLDEST_NONE") : t("INBOX.OLDEST", { age: ageText(age) })}</span>
        )}
      </div>
      {problem && (
        <p className="wbx-ev-error" role="alert">
          {t(PROBLEM_KEYS[problem])}{" "}
          <button type="button" className="wbx-link" onClick={() => inbox.refresh()}>
            {t("EVENTS.REFRESH")}
          </button>
        </p>
      )}
      {notice === "slow" && overview && age !== null && (
        <output className="wbx-inbox-notice">{t("INBOX.NOTICE_SLOW", { age: ageText(age), minutes: overview.windowMinutes })}</output>
      )}
      {notice === "growing" && overview && <output className="wbx-inbox-notice">{t("INBOX.NOTICE_GROWING", { count: countText(overview.counts.queued) })}</output>}
      <p className="wbx-note">
        {t(`INBOX.HELP_${viewKey(view)}`, { tries: overview?.maxTries ?? 5, hours: overview?.parkedKeepHours ?? 24, days: keepDays })}
      </p>
    </section>
  );
};
