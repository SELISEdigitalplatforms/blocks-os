import { useQueries, useQuery } from "@tanstack/react-query";
import { FUNCTION_APP_QUERY_KEY } from "@/modules/logic/function-app/constants/function-app.constant";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import type { ILogFilters, IRunFilters } from "@/modules/logic/function-app/types/functions-editor.types";

const MONITOR_KEY = [FUNCTION_APP_QUERY_KEY, "monitor"];

/** Floors to the minute, so the time window is a stable query key (no request per render). */
export const minuteFloor = (ms: number) => new Date(Math.floor(ms / 60_000) * 60_000).toISOString();

export const useRuns = (functionId: string | null, page: number, size: number, options?: { autoRefresh?: boolean }) =>
  useQuery({
    queryKey: [...MONITOR_KEY, "runs", functionId ?? "", page, size],
    queryFn: () => functionAppService.getRuns(functionId, page, size),
    refetchInterval: options?.autoRefresh ? 5_000 : false,
  });

export const useRun = (requestId: string | null | undefined) =>
  useQuery({
    queryKey: [...MONITOR_KEY, "run", requestId],
    queryFn: () => functionAppService.getRun(requestId as string),
    enabled: !!requestId,
  });

export const useStats = (minutes: number, functionId?: string | null, options?: { refetchInterval?: number | false; enabled?: boolean }) => {
  return useQuery({
    queryKey: [...MONITOR_KEY, "stats", minutes, functionId ?? ""],
    // The window is taken when the request starts, so the key stays stable between renders.
    queryFn: () => {
      const now = Date.now();
      return functionAppService.getStats(minuteFloor(now - minutes * 60_000), minuteFloor(now + 60_000), functionId);
    },
    refetchInterval: options?.refetchInterval ?? false,
    enabled: options?.enabled ?? true,
    staleTime: 30_000,
  });
};

/** One list row: runs in the last 24 h and the newest run. */
export const useFunctionRunSummary = (functionId: string) => {
  const stats = useStats(24 * 60, functionId);
  const last = useRuns(functionId, 0, 1);
  return {
    runs24h: stats.data ? stats.data.reduce((sum, point) => sum + point.count, 0) : null,
    lastRunAt: last.data?.items[0]?.endedAt ?? null,
    hasLoaded: stats.isFetched && last.isFetched,
  };
};

export const usePodEvents = (size = 10, options?: { refetchInterval?: number | false }) =>
  useQuery({
    queryKey: [...MONITOR_KEY, "pod-events", size],
    queryFn: () => functionAppService.getPodEvents(0, size),
    refetchInterval: options?.refetchInterval ?? false,
  });

export const useAudit = (size = 10, options?: { refetchInterval?: number | false }) =>
  useQuery({
    queryKey: [...MONITOR_KEY, "audit", size],
    queryFn: () => functionAppService.getAudit(0, size),
    refetchInterval: options?.refetchInterval ?? false,
  });

/** Most functions the dashboard reads per-function stats for (one request each). */
export const MAX_FUNCTION_STATS = 20;

/** The last `minutes` of minute stats for each function (the dashboard's per-function table). */
export const useFunctionStats = (functionIds: string[], minutes: number, options?: { refetchInterval?: number | false }) =>
  useQueries({
    queries: functionIds.slice(0, MAX_FUNCTION_STATS).map((functionId) => ({
      queryKey: [...MONITOR_KEY, "stats", minutes, functionId],
      queryFn: () => {
        const now = Date.now();
        return functionAppService.getStats(minuteFloor(now - minutes * 60_000), minuteFloor(now + 60_000), functionId);
      },
      refetchInterval: options?.refetchInterval ?? false,
      staleTime: 30_000,
    })),
  });

/** How often the Runs and Logs panels read again while they are live. */
export const LIVE_REFRESH_MS = 3_000;

/** Runs with the server-side filters (outcome, trigger, time window). Live = read again every few seconds. */
export const useRunsFiltered = (filters: IRunFilters, page: number, size: number, options?: { live?: boolean }) =>
  useQuery({
    queryKey: [...MONITOR_KEY, "runs-filtered", filters, page, size],
    queryFn: () => functionAppService.getRunsFiltered(filters, page, size),
    refetchInterval: options?.live ? LIVE_REFRESH_MS : false,
  });

/** Log lines of all runs, newest first. The endpoint is new: an older server answers 404, which the panel shows as "not available". */
export const useLogs = (filters: ILogFilters, page: number, size: number, options?: { live?: boolean }) =>
  useQuery({
    queryKey: [...MONITOR_KEY, "logs", filters, page, size],
    queryFn: () => functionAppService.getLogs(filters, page, size),
    refetchInterval: options?.live ? LIVE_REFRESH_MS : false,
    retry: false,
  });
