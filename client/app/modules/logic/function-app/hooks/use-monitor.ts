import { useInfiniteQuery, useQueries, useQuery } from "@tanstack/react-query";
import { FUNCTION_APP_QUERY_KEY } from "@/modules/logic/function-app/constants/function-app.constant";
import { functionBeService } from "@/modules/logic/function-app/services/function-be.service";
import { nextCursor } from "@/modules/logic/function-app/components/runs-panel/run-model";
import { lastDays, recentWindow } from "@/modules/logic/function-app/utils/daily-summary";
import { rangeWindow } from "@/modules/logic/function-app/utils/range-stats";
import { FnServiceError } from "@/modules/logic/function-app/services/fn-service.client";
import type { IFunctionRunFilters, IMinutePoint, IRunDailyPoint } from "@/modules/logic/function-app/types/function-app.types";
import type { IStatsSummary } from "@/modules/logic/function-app/types/dashboard.types";

/** Key of every monitor query (stats, instances, uptime, runs, events): invalidate this to read the dashboard again. */
export const MONITOR_KEY = [FUNCTION_APP_QUERY_KEY, "monitor"];

/** Floors to the minute, so the time window is a stable query key (no request per render). */
export const minuteFloor = (ms: number) => new Date(Math.floor(ms / 60_000) * 60_000).toISOString();

/** Key of every run query (list, pages, one run): invalidate this to read runs again. */
export const RUNS_KEY = [...MONITOR_KEY, "runs"];

/** The latest runs (one page, newest first) from the run history; the dashboard and the Runs side bar read this. */
export const useRuns = (filters: Pick<IFunctionRunFilters, "functionId" | "status">, limit: number, options?: { autoRefresh?: boolean }) =>
  useQuery({
    queryKey: [...RUNS_KEY, "list", filters.functionId ?? "", filters.status ?? "", limit],
    queryFn: () => functionBeService.getRuns({ ...filters, limit }),
    refetchInterval: options?.autoRefresh ? 5_000 : false,
  });

/** One run with its error rows and stored log lines. 404 = unknown or older than the project's run retention (the screen says so). */
export const useRun = (requestId: string | null | undefined) =>
  useQuery({
    queryKey: [...RUNS_KEY, "one", requestId],
    queryFn: () => functionBeService.getRun(requestId as string),
    enabled: !!requestId,
    retry: false,
  });

export const useStats = (minutes: number, functionId?: string | null, options?: { refetchInterval?: number | false; enabled?: boolean }) => {
  return useQuery({
    queryKey: [...MONITOR_KEY, "stats", minutes, functionId ?? ""],
    // The window is taken when the request starts, so the key stays stable between renders. A range longer than 7 days
    // reads the minute stats of its last 7 UTC days (the older days come from the daily summary).
    queryFn: () => {
      const { from, to } = rangeWindow(minutes, Date.now());
      return functionBeService.getStats(from, to, functionId);
    },
    refetchInterval: options?.refetchInterval ?? false,
    enabled: options?.enabled ?? true,
    staleTime: 30_000,
  });
};

/** The daily run summary of the last `days` UTC days (today included), of all functions or one. */
export const useDailyStats = (days: number, functionId: string | null) =>
  useQuery({
    queryKey: [...MONITOR_KEY, "daily", days, functionId ?? ""],
    queryFn: () => {
      const { from, to } = lastDays(Date.now(), days);
      return functionBeService.getDailyStats(from, to, functionId);
    },
    staleTime: 10 * 60_000,
  });

/** Minute stats since 00:00 UTC yesterday, of all functions or one: the days the daily summary may not have yet. */
export const useRecentDayStats = (functionId: string | null, options?: { refetchInterval?: number | false }) =>
  useQuery({
    queryKey: [...MONITOR_KEY, "recent-days", functionId ?? ""],
    queryFn: () => {
      const { from, to } = recentWindow(Date.now());
      return functionBeService.getStats(from, to, functionId);
    },
    refetchInterval: options?.refetchInterval ?? false,
    staleTime: 60_000,
  });

/** CPU, memory and readiness per pod over the range. */
export const usePodStats = (minutes: number, options?: { refetchInterval?: number | false }) =>
  useQuery({
    queryKey: [...MONITOR_KEY, "pod-stats", minutes],
    queryFn: () => functionBeService.getPodStats(minutes),
    refetchInterval: options?.refetchInterval ?? false,
    staleTime: 30_000,
  });

/** Uptime share and the up/down buckets over the range. */
export const useUptime = (minutes: number, options?: { refetchInterval?: number | false }) =>
  useQuery({
    queryKey: [...MONITOR_KEY, "uptime", minutes],
    queryFn: () => functionBeService.getUptime(minutes),
    refetchInterval: options?.refetchInterval ?? false,
    staleTime: 30_000,
  });

/** One pod's detail; read only while its side sheet is open. */
export const usePodDetail = (name: string | null) =>
  useQuery({
    queryKey: [...MONITOR_KEY, "pod", name],
    queryFn: () => functionBeService.getPod(name as string),
    enabled: !!name,
    retry: false,
  });

export const usePodEvents = (size = 10, options?: { refetchInterval?: number | false }) =>
  useQuery({
    queryKey: [...MONITOR_KEY, "pod-events", size],
    queryFn: () => functionBeService.getPodEvents(0, size),
    refetchInterval: options?.refetchInterval ?? false,
  });

export const useAudit = (size = 10, options?: { refetchInterval?: number | false }) =>
  useQuery({
    queryKey: [...MONITOR_KEY, "audit", size],
    queryFn: () => functionBeService.getAudit(0, size),
    refetchInterval: options?.refetchInterval ?? false,
  });

/** A summary built from the minute points, for a service without `/stats/summary`: totals only, p95 = the worst minute. */
const summaryFromMinutes = (from: string, to: string, points: readonly IMinutePoint[]): IStatsSummary => {
  const count = points.reduce((sum, point) => sum + point.count, 0);
  const totalMs = points.reduce((sum, point) => sum + point.avgMs * point.count, 0);
  const p50Sum = points.reduce((sum, point) => sum + point.p50Ms * point.count, 0);
  return {
    from,
    to,
    total: {
      count,
      errors: points.reduce((sum, point) => sum + point.errors, 0),
      coldStarts: points.reduce((sum, point) => sum + point.coldStarts, 0),
      avgMs: count > 0 ? totalMs / count : 0,
      maxMs: points.reduce((max, point) => Math.max(max, point.maxMs), 0),
      p50Ms: count > 0 ? Math.round(p50Sum / count) : 0,
      p95Ms: points.reduce((max, point) => (point.count > 0 ? Math.max(max, point.p95Ms) : max), 0),
    },
    functions: [],
  };
};

export interface IRangeSummary {
  summary: IStatsSummary;
  /** Daily summary items of the days before the minute stats (only for ranges longer than 7 days). */
  daily: IRunDailyPoint[];
  /** The service has no per-function summary yet: totals come from the minute stats, no per-function rows. */
  partial: boolean;
}

const readSummary = async (from: string, to: string): Promise<{ summary: IStatsSummary; partial: boolean }> => {
  try {
    const summary = await functionBeService.getStatsSummary(from, to);
    if (summary) return { summary, partial: false };
  } catch (error) {
    if (!(error instanceof FnServiceError && error.status === 404)) throw error;
  }
  return { summary: summaryFromMinutes(from, to, await functionBeService.getStats(from, to)), partial: true };
};

/** The range's totals, project and per function (one request), plus the daily summary of days older than 7 days. */
export const useRangeSummary = (minutes: number, options?: { refetchInterval?: number | false }) =>
  useQuery({
    queryKey: [...MONITOR_KEY, "summary", minutes],
    queryFn: async (): Promise<IRangeSummary> => {
      const window = rangeWindow(minutes, Date.now());
      const [{ summary, partial }, daily] = await Promise.all([
        readSummary(window.from, window.to),
        window.daily ? functionBeService.getDailyStats(window.daily.from, window.daily.to, null) : Promise.resolve(null),
      ]);
      return { summary, daily: daily?.items ?? [], partial };
    },
    refetchInterval: options?.refetchInterval ?? false,
    staleTime: 30_000,
  });

/** How often the Runs and Logs panels read again while they are live. */
export const LIVE_REFRESH_MS = 3_000;

/** Runs of the run history, newest first, `pageSize` per page; the next page is the runs older than the last one shown. Live = read again every few seconds. */
export const useRunPages = (status: "ok" | "error" | undefined, pageSize: number, options?: { live?: boolean }) =>
  useInfiniteQuery({
    queryKey: [...RUNS_KEY, "pages", status ?? "", pageSize],
    initialPageParam: undefined as string | undefined,
    queryFn: ({ pageParam }) => functionBeService.getRuns({ status, limit: pageSize, before: pageParam }),
    getNextPageParam: (last) => nextCursor(last.runs, pageSize),
    refetchInterval: options?.live ? LIVE_REFRESH_MS : false,
  });

/** The stored lines of the latest failed runs (one request per run; lines are stored only for failed runs). */
export const useFailedRunDetails = (requestIds: string[]) =>
  useQueries({
    queries: requestIds.map((requestId) => ({
      queryKey: [...RUNS_KEY, "one", requestId],
      queryFn: () => functionBeService.getRun(requestId),
      retry: false,
      staleTime: 30_000,
    })),
  });
