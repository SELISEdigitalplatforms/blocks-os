import { useEffect, useMemo, useRef, useState } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { useT } from "@seliseblocks/genesis-os";
import { RunDetail } from "@/modules/logic/function-app/components/runs-panel/run-detail";
import { StatusPill } from "@/modules/logic/function-app/components/runs-panel/run-parts";
import { useRunsUi } from "@/modules/logic/function-app/components/runs-panel/runs-store";
import { filterRuns, statusParam, toRunRows, triggerName, type IRunRow, type RunFilter } from "@/modules/logic/function-app/components/runs-panel/run-model";
import "@/modules/logic/function-app/components/runs-panel/features.css";
import { Sash } from "@/modules/logic/function-app/components/workbench/parts/sash";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { useLive } from "@/modules/logic/function-app/hooks/use-live";
import { RUNS_KEY, useRunPages } from "@/modules/logic/function-app/hooks/use-monitor";
import { formatDuration, formatRelativeTime } from "@/modules/logic/lib/format";

const PAGE_SIZE = 50;
const LIST_WIDTH = { DEFAULT: 360, MIN: 240, DETAIL_MIN: 260 } as const;
const FILTERS: readonly RunFilter[] = ["all", "failed"];
const FILTER_KEY: Readonly<Record<RunFilter, string>> = {
  all: "RUNS_PANEL.FILTER_ALL",
  failed: "RUNS_PANEL.FILTER_FAILED",
};

/** While Live is on, a `live` event of the stream (every few seconds) reads the runs again at once. */
const LiveTicker = () => {
  const queryClient = useQueryClient();
  const { live } = useLive();
  const at = live?.at;
  useEffect(() => {
    if (at) queryClient.invalidateQueries({ queryKey: RUNS_KEY }).catch(() => undefined);
  }, [at, queryClient]);
  return null;
};

const RunRow = ({ row, selected, onSelect }: Readonly<{ row: IRunRow; selected: boolean; onSelect: () => void }>) => (
  <button type="button" className="wbx-row" data-selected={selected} onClick={onSelect}>
    <StatusPill status={row.status} />
    <span className="wbx-row-time">{formatRelativeTime(row.endedAt)}</span>
    <span className="wbx-row-note">
      {triggerName(row.trigger)} · {row.functionId}
    </span>
    <span className="wbx-bar" data-failed={row.status === "failed"} aria-hidden="true">
      <span style={{ width: `${row.durationPercent}%` }} />
    </span>
    <span className="wbx-row-duration">{formatDuration(row.durationMs)}</span>
  </button>
);

const RunsList = ({
  rows,
  state,
  selectedKey,
  onSelect,
}: Readonly<{ rows: IRunRow[]; state: "loading" | "failed" | "ready"; selectedKey: string | null; onSelect: (row: IRunRow) => void }>) => {
  const { t } = useT(FUNCTION_APP_MODULE);
  if (state === "loading") return <p className="wbx-empty">{t("RUNS_PANEL.LOADING")}</p>;
  if (state === "failed") return <p className="wbx-empty">{t("RUNS_PANEL.LOAD_FAILED")}</p>;
  if (rows.length === 0) return <p className="wbx-empty">{t("RUNS_PANEL.EMPTY")}</p>;
  return (
    <>
      {rows.map((row) => (
        <RunRow key={row.key} row={row} selected={row.key === selectedKey} onSelect={() => onSelect(row)} />
      ))}
    </>
  );
};

/** RUNS tab of the bottom panel: calls of your functions, newest first, with the chosen run's details beside them. */
export const RunsPanel = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  const [filter, setFilter] = useState<RunFilter>("all");
  const [live, setLive] = useState(false);
  const selectedRequestId = useRunsUi((state) => state.selectedRequestId);
  const select = useRunsUi((state) => state.select);
  const [listWidth, setListWidth] = useState<number>(LIST_WIDTH.DEFAULT);
  const dragStart = useRef<number>(LIST_WIDTH.DEFAULT);
  const root = useRef<HTMLDivElement>(null);

  const { data, isLoading, isError, hasNextPage, isFetchingNextPage, fetchNextPage } = useRunPages(statusParam(filter), PAGE_SIZE, { live });
  const rows = useMemo(() => filterRuns(toRunRows(data?.pages.flatMap((page) => page.runs) ?? []), filter), [data, filter]);
  const selected = rows.find((row) => row.requestId === selectedRequestId) ?? rows[0] ?? null;
  const retentionDays = data?.pages[0]?.retentionDays;

  const drag = (delta: number) => {
    const total = root.current?.getBoundingClientRect().width ?? 0;
    const width = dragStart.current + delta;
    setListWidth(Math.max(LIST_WIDTH.MIN, total > 0 ? Math.min(width, total - LIST_WIDTH.DETAIL_MIN) : width));
  };

  let state: "loading" | "failed" | "ready" = "ready";
  if (isLoading) state = "loading";
  else if (isError) state = "failed";

  return (
    <div ref={root} className="wbx-split">
      {live && <LiveTicker />}
      <div className="wbx-list" style={{ width: listWidth }}>
        <div className="wbx-toolbar">
          {FILTERS.map((item) => (
            <button key={item} type="button" className="wbx-chip" aria-pressed={filter === item} onClick={() => setFilter(item)}>
              {t(FILTER_KEY[item])}
            </button>
          ))}
          <button type="button" className="wbx-live" aria-pressed={live} onClick={() => setLive(!live)}>
            <span className="wbx-dot" aria-hidden="true" />
            <span>{t("RUNS_PANEL.LIVE")}</span>
          </button>
        </div>
        {retentionDays ? <p className="wbx-note">{t("RUNS_PANEL.RETENTION_NOTE", { days: retentionDays })}</p> : null}
        <div className="wbx-scroll">
          <RunsList rows={rows} state={state} selectedKey={selected?.key ?? null} onSelect={(row) => select(row.requestId)} />
          {hasNextPage && (
            <button type="button" className="wbx-btn" disabled={isFetchingNextPage} onClick={() => fetchNextPage().catch(() => undefined)}>
              {t("RUNS_PANEL.LOAD_MORE")}
            </button>
          )}
        </div>
      </div>
      <Sash
        orientation="vertical"
        label={t("RUNS_PANEL.RESIZE")}
        onDragStart={() => {
          dragStart.current = listWidth;
        }}
        onDrag={drag}
        onReset={() => setListWidth(LIST_WIDTH.DEFAULT)}
      />
      <div className="wbx-detail">{selected ? <RunDetail row={selected} /> : <p className="wbx-empty">{t("RUNS_PANEL.PICK_A_RUN")}</p>}</div>
    </div>
  );
};
