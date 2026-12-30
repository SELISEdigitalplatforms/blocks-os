import { useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import { useT } from "@seliseblocks/genesis-os";
import { useAppLogRequest } from "@/modules/logic/function-app/components/app-log/app-log-request";
import { AppLogRow } from "@/modules/logic/function-app/components/app-log/app-log-row";
import "@/modules/logic/function-app/components/app-log/app-log.css";
import "@/modules/logic/function-app/components/runs-panel/features.css";
import { useRunsUi } from "@/modules/logic/function-app/components/runs-panel/runs-store";
import { runCommand, WORKBENCH_COMMANDS } from "@/modules/logic/function-app/components/workbench/extensions";
import { RUNS_PANEL_TAB } from "@/modules/logic/function-app/components/workbench/state/ui-store";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useTenantStatus } from "@/modules/logic/function-app/hooks/use-deploys";
import { useAppLog, type AppLogStatus } from "@/modules/logic/function-app/hooks/use-app-log";
import { useWorkspace } from "@/modules/logic/function-app/hooks/use-workspace";
import type { AppLogKind, AppLogLevel, IAppLogFilter } from "@/modules/logic/function-app/types/app-log.types";
import { NO_FILTER } from "@/modules/logic/function-app/utils/app-log";
import { functionIds } from "@/modules/logic/function-app/utils/workspace";

const LEVELS: readonly AppLogLevel[] = ["info", "warn", "error"];
const KINDS: readonly AppLogKind[] = ["log", "call", "app"];
/** Search text is sent to the service after the viewer stops typing for this long. */
const SEARCH_DELAY_MS = 350;
/** Closer than this to the bottom counts as "at the bottom" (auto-scroll stays on). */
const BOTTOM_SLACK_PX = 24;

const STATUS_KEY: Readonly<Record<AppLogStatus, string>> = {
  off: "APP_LOG.STATUS_OFF",
  connecting: "APP_LOG.STATUS_CONNECTING",
  live: "APP_LOG.STATUS_LIVE",
  reconnecting: "APP_LOG.STATUS_RECONNECTING",
  stopped: "APP_LOG.STATUS_STOPPED",
};

/** Why the stream stopped, by the HTTP status the service answered. */
const STOPPED_KEY: Readonly<Record<number, string>> = {
  401: "LIVE_LOGS.STOPPED_401",
  403: "LIVE_LOGS.STOPPED_403",
  404: "LIVE_LOGS.STOPPED_404",
  429: "LIVE_LOGS.STOPPED_429",
};

const openRun = (requestId: string) => {
  useRunsUi.getState().select(requestId);
  runCommand(WORKBENCH_COMMANDS.SHOW_PANEL_TAB, RUNS_PANEL_TAB);
};

/** The search text, applied to the filter only after a short pause in typing. */
const useDebounced = (value: string) => {
  const [settled, setSettled] = useState(value);
  useEffect(() => {
    const timer = setTimeout(() => setSettled(value), SEARCH_DELAY_MS);
    return () => clearTimeout(timer);
  }, [value]);
  return settled;
};

/** Filter controls: function, level, kind and text. */
const AppLogFilters = ({
  filter,
  text,
  onChange,
  onText,
}: Readonly<{ filter: IAppLogFilter; text: string; onChange: (next: Partial<IAppLogFilter>) => void; onText: (value: string) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const { data: workspace } = useWorkspace();
  const functions = useMemo(() => functionIds(workspace), [workspace]);
  return (
    <>
      <select aria-label={t("APP_LOG.FILTER_FUNCTION")} value={filter.functionId} onChange={(event) => onChange({ functionId: event.target.value })}>
        <option value="">{t("APP_LOG.ALL_FUNCTIONS")}</option>
        {functions.map((id) => (
          <option key={id} value={id}>
            {id}
          </option>
        ))}
      </select>
      <select aria-label={t("APP_LOG.FILTER_LEVEL")} value={filter.level} onChange={(event) => onChange({ level: event.target.value as IAppLogFilter["level"] })}>
        <option value="">{t("APP_LOG.ALL_LEVELS")}</option>
        {LEVELS.map((level) => (
          <option key={level} value={level}>
            {t(`APP_LOG.LEVEL_${level.toUpperCase()}`)}
          </option>
        ))}
      </select>
      <select aria-label={t("APP_LOG.FILTER_KIND")} value={filter.kind} onChange={(event) => onChange({ kind: event.target.value as IAppLogFilter["kind"] })}>
        <option value="">{t("APP_LOG.ALL_KINDS")}</option>
        {KINDS.map((kind) => (
          <option key={kind} value={kind}>
            {t(`APP_LOG.KIND_${kind.toUpperCase()}`)}
          </option>
        ))}
      </select>
      <input type="search" aria-label={t("APP_LOG.SEARCH")} placeholder={t("APP_LOG.SEARCH")} maxLength={200} value={text} onChange={(event) => onText(event.target.value)} />
    </>
  );
};

/** Text for an empty list: asleep, nothing yet, or nothing for this filter. */
const useEmptyKey = (filtered: boolean) => {
  const { data: status } = useTenantStatus();
  if (filtered) return "APP_LOG.EMPTY_FILTER";
  return status?.state === "sleeping" ? "APP_LOG.EMPTY_SLEEPING" : "APP_LOG.EMPTY";
};

/**
 * LOGS tab of the bottom panel: every log, call and app line of all functions (last hour first, then live), with
 * filters, pause, clear (view only) and "load older" (up to 24 hours). Auto-scroll stops when you scroll up.
 */
export const AppLogPanel = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const request = useAppLogRequest((state) => state.request);
  const [selects, setSelects] = useState<IAppLogFilter>(NO_FILTER);
  const [text, setText] = useState("");
  // A request from another screen ("Live logs", "Show <name> logs") replaces the filter: that function, or all. It is used
  // once: applied while rendering (so the first paint already has it), then cleared from the store.
  const [applied, setApplied] = useState<number | null>(null);
  if (request && request.seq !== applied) {
    setApplied(request.seq);
    setSelects({ ...NO_FILTER, functionId: request.functionId });
    setText("");
  }
  useEffect(() => {
    if (request) useAppLogRequest.getState().clear();
  }, [request]);
  const q = useDebounced(text.trim());
  const filter = useMemo(() => ({ ...selects, q }), [selects, q]);
  const log = useAppLog(filter);
  const emptyKey = useEmptyKey(filter.functionId !== "" || filter.level !== "" || filter.kind !== "" || q !== "");
  const list = useRef<HTMLDivElement>(null);
  const stick = useRef(true);

  useLayoutEffect(() => {
    const element = list.current;
    if (element && stick.current) element.scrollTop = element.scrollHeight;
  }, [log.lines]);

  const onScroll = () => {
    const element = list.current;
    if (element) stick.current = element.scrollHeight - element.scrollTop - element.clientHeight < BOTTOM_SLACK_PX;
  };

  const body = () => {
    if (log.loading && log.lines.length === 0) return <p className="wbx-empty">{t("APP_LOG.LOADING")}</p>;
    if (log.historyError && log.lines.length === 0) {
      return (
        <p className="wbx-empty" role="alert">
          {t("APP_LOG.LOAD_FAILED")}{" "}
          <button type="button" className="wbx-btn" onClick={log.retry}>
            {t("APP_LOG.RETRY")}
          </button>
        </p>
      );
    }
    if (log.lines.length === 0) return <p className="wbx-empty">{t(emptyKey)}</p>;
    return log.lines.map((line) => <AppLogRow key={line.id} line={line} onOpenRun={openRun} />);
  };

  return (
    <div className="wal">
      <div className="wal-bar">
        <AppLogFilters filter={selects} text={text} onChange={(next) => setSelects((current) => ({ ...current, ...next }))} onText={setText} />
        <button type="button" className="wbx-btn" aria-pressed={log.paused} onClick={() => log.pauseTo(!log.paused)}>
          {log.paused ? t("APP_LOG.RESUME", { count: log.held }) : t("APP_LOG.PAUSE")}
        </button>
        <button type="button" className="wbx-btn" disabled={log.lines.length === 0} onClick={log.clear}>
          {t("APP_LOG.CLEAR")}
        </button>
        <output className="wal-state">
          <span className="wbx-dot" data-live={log.status === "live"} aria-hidden="true" />
          {t(STATUS_KEY[log.status])}
        </output>
      </div>
      {log.stoppedBy !== null && (
        <p className="wbx-muted wbx-small" role="alert" style={{ margin: "2px 10px" }}>
          {t(STOPPED_KEY[log.stoppedBy] ?? "LIVE_LOGS.STOPPED_404")}
        </p>
      )}
      {log.dropped > 0 && (
        <p className="wbx-muted wbx-small" style={{ margin: "2px 10px" }}>
          {t("LIVE_LOGS.DROPPED", { count: log.dropped })}
        </p>
      )}
      <div ref={list} className="wal-list" onScroll={onScroll} aria-label={t("APP_LOG.TITLE")}>
        {log.canLoadOlder && !log.historyError && (
          <button type="button" className="wbx-btn wal-more" disabled={log.loadingOlder} onClick={() => log.loadOlder().catch(() => undefined)}>
            {t("APP_LOG.LOAD_OLDER")}
          </button>
        )}
        {body()}
      </div>
    </div>
  );
};
