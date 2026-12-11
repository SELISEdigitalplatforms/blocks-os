import { useInfiniteQuery, useQueries, useQuery } from "@tanstack/react-query";
import { FUNCTION_APP_QUERY_KEY } from "@/modules/logic/function-app/constants/function-app.constant";
import { functionBeService } from "@/modules/logic/function-app/services/function-be.service";
import { nextCursor } from "@/modules/logic/function-app/components/runs-panel/run-model";
import { lastDays } from "@/modules/logic/function-app/utils/daily-summary";
import type { IFunctionRunFilters } from "@/modules/logic/function-app/types/function-app.types";

const MONITOR_KEY = [FUNCTION_APP_QUERY_KEY, "monitor"];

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
    // The window is taken when the request starts, so the key stays stable between renders.
    queryFn: () => {
      const now = Date.now();
      return functionBeService.getStats(minuteFloor(now - minutes * 60_000), minuteFloor(now + 60_000), functionId);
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

/** Most functions the dashboard reads per-function stats for (one request each). */
export const MAX_FUNCTION_STATS = 20;

/** The last `minutes` of minute stats for each function (the dashboard's per-function table). */
export const useFunctionStats = (functionIds: string[], minutes: number, options?: { refetchInterval?: number | false }) =>
  useQueries({
    queries: functionIds.slice(0, MAX_FUNCTION_STATS).map((functionId) => ({
      queryKey: [...MONITOR_KEY, "stats", minutes, functionId],
      queryFn: () => {
        const now = Date.now();
        return functionBeService.getStats(minuteFloor(now - minutes * 60_000), minuteFloor(now + 60_000), functionId);
      },
      refetchInterval: options?.refetchInterval ?? false,
      staleTime: 30_000,
    })),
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
