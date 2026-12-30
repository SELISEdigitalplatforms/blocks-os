import { useRef, useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { ConfirmDialog } from "@/components/confirm-dialog/confirm-dialog";
import "@/modules/logic/function-app/components/runs-panel/features.css";
import "@/modules/logic/function-app/components/app-log/app-log.css";
import "@/modules/logic/function-app/components/events/events.css";
import { EventDetail } from "@/modules/logic/function-app/components/events/event-detail";
import { EVENT_STATUSES, sourceKey, statusKey, STATUS_PILL } from "@/modules/logic/function-app/components/events/event-model";
import { FunctionSelect } from "@/modules/logic/function-app/components/events/function-select";
import { InboxLists } from "@/modules/logic/function-app/components/events/inbox-lists";
import { InboxSummary } from "@/modules/logic/function-app/components/events/inbox-summary";
import { useEventsUi } from "@/modules/logic/function-app/components/events/events-store";
import { Sash } from "@/modules/logic/function-app/components/workbench/parts/sash";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useEvents } from "@/modules/logic/function-app/hooks/use-events";
import { useInbox } from "@/modules/logic/function-app/hooks/use-inbox";
import type { EventStatus, IEventFilter, IEventItem } from "@/modules/logic/function-app/types/events.types";
import { formatAbsoluteTime, formatRelativeTime } from "@/modules/logic/lib/format";

const FALLBACK_KEEP_DAYS = 7;
const LIST_WIDTH = { DEFAULT: 420, MIN: 260, DETAIL_MIN: 260 } as const;

const EventRow = ({ item, selected, onSelect }: Readonly<{ item: IEventItem; selected: boolean; onSelect: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <button type="button" className="wbx-row" data-selected={selected} onClick={onSelect}>
      <span className="wbx-pill" data-kind={STATUS_PILL[item.status]}>
        {t(statusKey(item.status))}
      </span>
      <span className="wbx-row-time" title={formatAbsoluteTime(item.lastAt)}>
        {formatRelativeTime(item.lastAt)}
      </span>
      <span className="wbx-row-note">
        {item.action ?? t(sourceKey(item.type))} → {item.functionId || t("EVENTS.UNKNOWN_FUNCTION")}
      </span>
      <span className="wbx-row-duration">{t("EVENTS.TRIES", { count: item.tries })}</span>
    </button>
  );
};

/** Filter controls: status and function (the list covers the last 7 days). */
const EventFilters = ({ filter, onChange }: Readonly<{ filter: IEventFilter; onChange: (next: Partial<IEventFilter>) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <>
      <select aria-label={t("EVENTS.FILTER_STATUS")} value={filter.status} onChange={(event) => onChange({ status: event.target.value as EventStatus | "" })}>
        <option value="">{t("EVENTS.ALL_STATUSES")}</option>
        {EVENT_STATUSES.map((status) => (
          <option key={status} value={status}>
            {t(statusKey(status))}
          </option>
        ))}
      </select>
      <FunctionSelect value={filter.functionId} onChange={(functionId) => onChange({ functionId })} />
    </>
  );
};

const emptyKey = (filter: IEventFilter) => (filter.status || filter.functionId ? "EVENTS.EMPTY_FILTER" : "EVENTS.EMPTY");

/**
 * The failed-events view of the EVENTS tab: background events (Actions, sends, queue items, schedule fires), one row per event over
 * all its tries, newest activity first, with the chosen event's timeline beside them. Failed events can run again or be
 * deleted (manage right; after a 403 the actions are taken away and the panel says why).
 */
const EventsView = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const filter = useEventsUi((state) => state.filter);
  const setFilter = useEventsUi((state) => state.setFilter);
  const selectedEventId = useEventsUi((state) => state.selectedEventId);
  const select = useEventsUi((state) => state.select);
  const events = useEvents(filter);
  const [confirmClear, setConfirmClear] = useState(false);
  const [listWidth, setListWidth] = useState<number>(LIST_WIDTH.DEFAULT);
  const dragStart = useRef<number>(LIST_WIDTH.DEFAULT);
  const root = useRef<HTMLDivElement>(null);
  const items = events.data?.items ?? [];
  const selectedId = selectedEventId ?? items[0]?.eventId ?? null;
  const canAct = !events.denied;
  const failedCount = events.data?.failed ?? 0;

  const changeFilter = (patch: Partial<IEventFilter>) => {
    setFilter(patch);
    events.firstPage();
  };

  const drag = (delta: number) => {
    const total = root.current?.getBoundingClientRect().width ?? 0;
    const width = dragStart.current + delta;
    setListWidth(Math.max(LIST_WIDTH.MIN, total > 0 ? Math.min(width, total - LIST_WIDTH.DETAIL_MIN) : width));
  };

  const renderList = () => {
    if (events.isLoading) return <p className="wbx-empty">{t("EVENTS.LOADING")}</p>;
    if (events.isError) return <p className="wbx-empty">{t("EVENTS.LOAD_FAILED")}</p>;
    if (items.length === 0) return <p className="wbx-empty">{t(emptyKey(filter))}</p>;
    return items.map((item) => <EventRow key={item.eventId} item={item} selected={item.eventId === selectedId} onSelect={() => select(item.eventId)} />);
  };

  return (
    <div ref={root} className="wbx-split">
      <div className="wbx-list" style={{ width: listWidth }}>
        <div className="wal-bar">
          <EventFilters filter={filter} onChange={changeFilter} />
          <button type="button" className="wbx-btn" onClick={() => events.refresh()}>
            {t("EVENTS.REFRESH")}
          </button>
          {canAct && failedCount > 0 && (
            <button type="button" className="wbx-btn" disabled={events.busy} onClick={() => setConfirmClear(true)}>
              {t("EVENTS.CLEAR_FAILED")}
            </button>
          )}
        </div>
        <p className="wbx-note">{t("EVENTS.NOTE", { days: events.data?.keepDays || FALLBACK_KEEP_DAYS })}</p>
        {events.readOnly && (
          <output className="wbx-note">
            {t("INBOX.READ_ONLY_NOTE")}
          </output>
        )}
        {events.actionError && (
          <p className="wbx-ev-error" role="alert">
            {t(events.actionError)}
          </p>
        )}
        <div className="wbx-scroll">{renderList()}</div>
        {(events.hasPrevious || events.hasNext) && (
          <div className="wbx-ev-pager">
            <button type="button" className="wbx-btn" disabled={!events.hasPrevious} onClick={events.previous}>
              {t("EVENTS.PREVIOUS")}
            </button>
            <span>{t("EVENTS.PAGE", { page: events.page })}</span>
            <button type="button" className="wbx-btn" disabled={!events.hasNext} onClick={events.next}>
              {t("EVENTS.NEXT")}
            </button>
          </div>
        )}
      </div>
      <Sash
        orientation="vertical"
        label={t("EVENTS.RESIZE")}
        onDragStart={() => {
          dragStart.current = listWidth;
        }}
        onDrag={drag}
        onReset={() => setListWidth(LIST_WIDTH.DEFAULT)}
      />
      <div className="wbx-detail">
        {selectedId ? (
          <EventDetail eventId={selectedId} canAct={canAct} busy={events.busy} onReplay={events.replay} onRemove={events.remove} />
        ) : (
          <p className="wbx-empty">{t("EVENTS.PICK_AN_EVENT")}</p>
        )}
      </div>
      <ConfirmDialog
        open={confirmClear}
        onOpenChange={setConfirmClear}
        title={t("EVENTS.CLEAR_TITLE")}
        description={t("EVENTS.CLEAR_TEXT", { count: failedCount })}
        confirmLabel={t("EVENTS.CLEAR_FAILED")}
        cancelLabel={t("common:CANCEL")}
        onConfirm={() => {
          events
            .clearFailed()
            .then(() => setConfirmClear(false))
            .catch(() => undefined);
        }}
        isPending={events.busy}
        destructive
      />
    </div>
  );
};

/**
 * EVENTS tab of the bottom panel. Top: the summary (Waiting, Retrying, Parked, Failed, Dead sends for the project or
 * the chosen function, the oldest waiting age and a notice when waiting is slow or growing). Below: the list of the
 * chosen tile; Failed is the events list with its timeline.
 */
export const EventsPanel = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const filter = useEventsUi((state) => state.filter);
  const setFilter = useEventsUi((state) => state.setFilter);
  const view = useEventsUi((state) => state.view);
  const setView = useEventsUi((state) => state.setView);
  const inbox = useInbox(filter.functionId);
  return (
    <div className="wbx-ev-root">
      <InboxSummary inbox={inbox} view={view} onView={setView} keepDays={FALLBACK_KEEP_DAYS} />
      <div className="wbx-ev-body">
        {view === "failed" ? (
          <EventsView />
        ) : (
          <>
            <div className="wal-bar">
              <FunctionSelect value={filter.functionId} onChange={(functionId) => setFilter({ functionId })} />
              <button type="button" className="wbx-btn" onClick={() => inbox.refresh()}>
                {t("EVENTS.REFRESH")}
              </button>
            </div>
            <InboxLists inbox={inbox} view={view} />
          </>
        )}
      </div>
    </div>
  );
};
