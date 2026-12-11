import { useT } from "@seliseblocks/genesis-os";
import { canActOn, reasonKey, sourceKey, statusKey, STATUS_PILL, stepKey } from "@/modules/logic/function-app/components/events/event-model";
import { useRunsUi } from "@/modules/logic/function-app/components/runs-panel/runs-store";
import { runCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import { RUNS_PANEL_TAB } from "@/modules/logic/function-app/components/workbench/state/ui-store";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useEventTimeline } from "@/modules/logic/function-app/hooks/use-events";
import type { IEventStep } from "@/modules/logic/function-app/types/events.types";
import { formatBytes } from "@/modules/logic/function-app/pages/playground-page/parts/common";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";
import { auditWho } from "@/modules/logic/function-app/utils/instance-label";
import { formatAbsoluteTime, formatDuration } from "@/modules/logic/lib/format";

/** Shows one run of the event in the RUNS panel. */
const openRun = (requestId: string) => {
  useRunsUi.getState().select(requestId);
  runCommand(WORKBENCH_COMMANDS.SHOW_PANEL_TAB, RUNS_PANEL_TAB);
};

const StepLine = ({ step }: Readonly<{ step: IEventStep }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <li className="wbx-ev-step" data-kind={step.kind} data-status={step.status}>
      <span className="wbx-ev-time">{formatAbsoluteTime(step.at)}</span>
      <span>
        {t(stepKey(step), { attempt: (step.attempt ?? 0) + 1, by: step.by ? auditWho({ actor: step.by, details: {} }) : "" })}
        {step.kind === "try" && (
          <>
            {" · "}
            {step.status === "ok" ? t("EVENTS.TRY_OK") : t("EVENTS.TRY_FAILED")}
            {step.durationMs === undefined ? null : ` · ${formatDuration(step.durationMs)}`}
            {step.errorCode && (
              <>
                {" · "}
                <code className="wbx-mono">{step.errorCode}</code>
              </>
            )}
            {step.requestId && (
              <>
                {" · "}
                <button type="button" className="wbx-link" onClick={() => openRun(step.requestId ?? "")}>
                  {t("EVENTS.OPEN_RUN")}
                </button>
              </>
            )}
          </>
        )}
        {step.kind === "failed" && (
          <>
            {" · "}
            {t(reasonKey(step.reason))}
            {step.errorCode && (
              <>
                {" · "}
                <code className="wbx-mono">{step.errorCode}</code>
              </>
            )}
            {step.message && <span className="wbx-ev-message">{step.message}</span>}
          </>
        )}
      </span>
    </li>
  );
};

interface IEventDetailProps {
  eventId: string;
  canAct: boolean;
  busy: boolean;
  onReplay: (id: string) => void;
  onRemove: (id: string) => void;
}

/** One event: what sent it, where it is now, and its steps (received, tries, retry, failure, replays). */
export const EventDetail = ({ eventId, canAct, busy, onReplay, onRemove }: Readonly<IEventDetailProps>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const timeline = useEventTimeline(eventId);
  if (timeline.isLoading) return <p className="wbx-empty">{t("EVENTS.LOADING")}</p>;
  if (timeline.isError) {
    return <p className="wbx-empty">{t(errorInfo(timeline.error).status === 404 ? "EVENTS.EVENT_GONE" : "EVENTS.DETAIL_FAILED")}</p>;
  }
  if (!timeline.data) return null;
  const { event, steps, size, idempotencyKey } = timeline.data;
  const failed = canActOn(event);
  const replayable = event.replayable === true;
  return (
    <div>
      <div className="wbx-title">
        <span className="wbx-pill" data-kind={STATUS_PILL[event.status]}>
          {t(statusKey(event.status))}
        </span>
        <span>
          {event.action ?? t(sourceKey(event.type))} → {event.functionId || t("EVENTS.UNKNOWN_FUNCTION")}
        </span>
      </div>
      <p className="wbx-muted wbx-small" style={{ margin: "2px 0 0" }}>
        {t("EVENTS.TRIES", { count: event.tries })}
        {size === undefined ? null : ` · ${t("EVENTS.SIZE", { size: formatBytes(size) })}`}
        {idempotencyKey ? ` · ${t("EVENTS.KEY", { key: idempotencyKey })}` : null}
        {" · "}
        <code className="wbx-mono">{event.eventId}</code>
      </p>
      {failed && canAct && (
        <div className="wbx-actions">
          <button
            type="button"
            className="wbx-btn wbx-btn-primary"
            disabled={busy || !replayable}
            title={replayable ? undefined : t("EVENTS.NOT_REPLAYABLE_HINT")}
            onClick={() => onReplay(event.eventId)}
          >
            {t("EVENTS.RUN_AGAIN")}
          </button>
          <button type="button" className="wbx-btn" disabled={busy} onClick={() => onRemove(event.eventId)}>
            {t("EVENTS.DELETE")}
          </button>
        </div>
      )}
      <ol className="wbx-ev-steps">
        {steps.map((step) => (
          <StepLine key={`${step.kind}-${step.at}-${step.requestId ?? ""}`} step={step} />
        ))}
      </ol>
    </div>
  );
};
