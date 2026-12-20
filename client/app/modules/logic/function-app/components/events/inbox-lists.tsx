import { useState, type ReactNode } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { ConfirmDialog } from "@/components/confirm-dialog/confirm-dialog";
import { sourceKey } from "@/modules/logic/function-app/components/events/event-model";
import { deadReasonKey } from "@/modules/logic/function-app/components/events/inbox-model";
import type { InboxState } from "@/modules/logic/function-app/components/events/inbox-summary";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import type { IInboxDeadSendRow, IInboxItemRow, IInboxParkedRow, InboxView } from "@/modules/logic/function-app/types/inbox.types";
import { formatAbsoluteTime, formatRelativeTime } from "@/modules/logic/lib/format";

const STATE_PILL: Readonly<Record<IInboxItemRow["state"], string>> = { queued: "info", scheduled: "info", backoff: "warn", running: "running" };

const Since = ({ at }: Readonly<{ at: string }>) => (
  <span className="wbx-row-time" title={formatAbsoluteTime(at)}>
    {formatRelativeTime(at)}
  </span>
);

const Target = ({ type, functionId }: Readonly<{ type: string; functionId: string }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <span className="wbx-row-note">
      {t(sourceKey(type))} → {functionId || t("EVENTS.UNKNOWN_FUNCTION")}
    </span>
  );
};

/** Waiting and retrying items: read only. */
const ItemRow = ({ row, maxTries }: Readonly<{ row: IInboxItemRow; maxTries: number }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <li className="wbx-inbox-row">
      <span className="wbx-pill" data-kind={STATE_PILL[row.state]}>
        {t(`INBOX.STATE_${row.state.toUpperCase()}`)}
      </span>
      <Since at={row.since} />
      <Target type={row.type} functionId={row.functionId} />
      <span className="wbx-row-duration">{t("INBOX.TRY_OF", { n: row.tryNumber, max: maxTries })}</span>
    </li>
  );
};

const DELETE_KEY = "EVENTS.DELETE";
const PARKED_DELETE = "parked-delete";
const DEAD_DELETE = "dead-delete";
const DEAD_RETRY = "dead-retry";

type Pending = { kind: typeof PARKED_DELETE | typeof DEAD_DELETE | typeof DEAD_RETRY; id: string } | null;

/** Texts of the confirm step. Retrying a dead send says it runs without the original user (their grant is not kept). */
const DIALOG_KEYS: Readonly<Record<NonNullable<Pending>["kind"], { title: string; text: string; confirm: string }>> = {
  [PARKED_DELETE]: { title: "INBOX.DELETE_PARKED_TITLE", text: "INBOX.DELETE_PARKED_TEXT", confirm: DELETE_KEY },
  [DEAD_DELETE]: { title: "INBOX.DELETE_DEAD_TITLE", text: "INBOX.DELETE_DEAD_TEXT", confirm: DELETE_KEY },
  [DEAD_RETRY]: { title: "INBOX.RETRY_TITLE", text: "INBOX.RETRY_NOTICE", confirm: "INBOX.RETRY" },
};

interface IActionsProps {
  canAct: boolean;
  busy: boolean;
}

const ParkedRow = ({ row, canAct, busy, onResume, onDelete }: Readonly<IActionsProps & { row: IInboxParkedRow; onResume: () => void; onDelete: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <li className="wbx-inbox-row">
      <Since at={row.since} />
      <Target type={row.type} functionId={row.functionId} />
      <span className="wbx-inbox-meta" title={formatAbsoluteTime(row.expiresAt)}>
        {t("INBOX.EXPIRES", { when: formatAbsoluteTime(row.expiresAt) })}
      </span>
      {canAct && (
        <span className="wbx-inbox-buttons">
          <button type="button" className="wbx-btn" disabled={busy} onClick={onResume}>
            {t("INBOX.RESUME")}
          </button>
          <button type="button" className="wbx-btn" disabled={busy} onClick={onDelete}>
            {t(DELETE_KEY)}
          </button>
        </span>
      )}
    </li>
  );
};

const DeadSendRow = ({ row, canAct, busy, onRetry, onDelete }: Readonly<IActionsProps & { row: IInboxDeadSendRow; onRetry: () => void; onDelete: () => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <li className="wbx-inbox-row">
      <Since at={row.failedAt} />
      <span className="wbx-row-note">
        {t(row.kind === "function" ? "INBOX.DEAD_TO_FUNCTION" : "INBOX.DEAD_TO_WORKFLOW", { target: row.target || t("EVENTS.UNKNOWN_FUNCTION") })}
        {row.fromFunctionId ? ` · ${t("INBOX.DEAD_FROM", { functionId: row.fromFunctionId })}` : ""}
      </span>
      <span className="wbx-inbox-meta">{t(deadReasonKey(row.reason))}</span>
      {canAct && (
        <span className="wbx-inbox-buttons">
          <button type="button" className="wbx-btn" disabled={busy} onClick={onRetry}>
            {t("INBOX.RETRY")}
          </button>
          <button type="button" className="wbx-btn" disabled={busy} onClick={onDelete}>
            {t(DELETE_KEY)}
          </button>
        </span>
      )}
    </li>
  );
};

const EMPTY_KEYS: Readonly<Record<Exclude<InboxView, "failed">, string>> = {
  waiting: "INBOX.EMPTY_WAITING",
  retrying: "INBOX.EMPTY_RETRYING",
  parked: "INBOX.EMPTY_PARKED",
  "dead-sends": "INBOX.EMPTY_DEAD_SENDS",
};

interface IInboxListsProps {
  inbox: InboxState;
  view: Exclude<InboxView, "failed">;
}

/**
 * The list under the summary for Waiting, Retrying, Parked or Dead sends. Waiting and Retrying are read only (the
 * oldest few); Parked can be resumed or deleted, Dead sends retried or deleted (manage right; one action at a time;
 * an item that is already gone just refreshes the list). Deleting asks first.
 */
export const InboxLists = ({ inbox, view }: Readonly<IInboxListsProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [pending, setPending] = useState<Pending>(null);
  const { data, busy } = inbox;
  const canAct = !inbox.denied;
  const buttons = { canAct, busy };

  const rows: ReactNode[] = [];
  let total = 0;
  if (data) {
    if (view === "waiting") {
      total = data.counts.queued.count + data.counts.scheduled.count;
      rows.push(...data.waiting.map((row) => <ItemRow key={row.eventId} row={row} maxTries={data.maxTries} />));
    } else if (view === "retrying") {
      total = data.counts.retrying.count;
      rows.push(...data.retrying.map((row) => <ItemRow key={row.eventId} row={row} maxTries={data.maxTries} />));
    } else if (view === "parked") {
      total = data.counts.parked.count;
      rows.push(
        ...data.parked.map((row) => (
          <ParkedRow
            key={row.eventId}
            row={row}
            {...buttons}
            onResume={() => inbox.resumeParked(row.eventId)}
            onDelete={() => setPending({ kind: PARKED_DELETE, id: row.eventId })}
          />
        )),
      );
    } else {
      total = data.counts.deadSends.count;
      rows.push(
        ...data.deadSends.map((row) => (
          <DeadSendRow key={row.id} row={row} {...buttons} onRetry={() => setPending({ kind: DEAD_RETRY, id: row.id })} onDelete={() => setPending({ kind: DEAD_DELETE, id: row.id })} />
        )),
      );
    }
  }

  const confirm = () => {
    const current = pending;
    setPending(null);
    if (current?.kind === PARKED_DELETE) inbox.deleteParked(current.id);
    if (current?.kind === DEAD_DELETE) inbox.deleteDeadSend(current.id);
    if (current?.kind === DEAD_RETRY) inbox.retryDeadSend(current.id);
  };

  const dialog = DIALOG_KEYS[pending?.kind ?? PARKED_DELETE];

  const body = () => {
    if (inbox.isLoading) return <p className="wbx-empty">{t("EVENTS.LOADING")}</p>;
    if (!data) return <p className="wbx-empty">{t("INBOX.UNAVAILABLE")}</p>;
    if (rows.length === 0) return <p className="wbx-empty">{t(EMPTY_KEYS[view])}</p>;
    return <ul className="wbx-inbox-list">{rows}</ul>;
  };

  return (
    <div className="wbx-inbox-view">
      {inbox.actionError && (
        <p className="wbx-ev-error" role="alert">
          {t(inbox.actionError)}
        </p>
      )}
      {inbox.readOnly && (
        <output className="wbx-note">
          {t("INBOX.READ_ONLY_NOTE")}
        </output>
      )}
      {data && view === "waiting" && data.counts.scheduled.count > 0 && (
        <p className="wbx-note">{t("INBOX.SCHEDULED_NOTE", { count: data.counts.scheduled.count })}</p>
      )}
      {data && rows.length > 0 && rows.length < total && <p className="wbx-note">{t("INBOX.SHOWING", { shown: rows.length, total })}</p>}
      <div className="wbx-scroll">{body()}</div>
      <ConfirmDialog
        open={pending !== null}
        onOpenChange={(open) => !open && setPending(null)}
        title={t(dialog.title)}
        description={t(dialog.text)}
        confirmLabel={t(dialog.confirm)}
        cancelLabel={t("common:CANCEL")}
        onConfirm={confirm}
        isPending={busy}
        destructive={pending?.kind !== DEAD_RETRY}
      />
    </div>
  );
};
