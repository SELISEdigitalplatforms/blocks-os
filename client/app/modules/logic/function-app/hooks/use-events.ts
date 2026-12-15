import { useState } from "react";
import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { FUNCTION_APP_QUERY_KEY } from "@/modules/logic/function-app/constants/function-app.constant";
import { useManageAccess } from "@/modules/logic/function-app/hooks/use-manage-access";
import { eventsService } from "@/modules/logic/function-app/services/events.service";
import type { IEventFilter } from "@/modules/logic/function-app/types/events.types";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";

export const EVENTS_KEY = [FUNCTION_APP_QUERY_KEY, "events"];
export const EVENTS_PAGE_SIZE = 20;
const FAILED_FILTER: IEventFilter = { status: "failed", functionId: "" };

const REFUSAL_KEYS: Readonly<Record<string, string>> = {
  FN_EVENT_NOT_REPLAYABLE: "EVENTS.ERROR_NOT_REPLAYABLE",
  FN_EVENT_DONE: "EVENTS.ERROR_DONE",
  FN_EVENT_NOT_FAILED: "EVENTS.ERROR_NOT_FAILED",
};

/** The text key for a refused action; the answer's own words are not shown. */
export const actionErrorKey = (error: unknown): string => {
  const { status, code } = errorInfo(error);
  if (status === 403) return "EVENTS.ERROR_FORBIDDEN";
  if (code && REFUSAL_KEYS[code]) return REFUSAL_KEYS[code];
  if (status === 404) return "EVENTS.ERROR_GONE";
  return "EVENTS.ERROR_ACTION";
};

/**
 * Background events of the project, one page at a time, newest activity first. Run again, delete and clear refresh the
 * list and the open timeline after they end, success or not (an event may have changed meanwhile). `denied` turns true
 * after a 403, so the panel stops offering the actions to a user without the manage right.
 */
export const useEvents = (filter: IEventFilter) => {
  const queryClient = useQueryClient();
  const [page, setPage] = useState(1);
  const [actionError, setActionError] = useState<string | null>(null);
  const [denied, setDenied] = useState(false);
  const { canManage } = useManageAccess();

  const list = useQuery({
    queryKey: [...EVENTS_KEY, "list", filter.status, filter.functionId, page, EVENTS_PAGE_SIZE],
    queryFn: () => eventsService.list(filter, page, EVENTS_PAGE_SIZE),
    placeholderData: keepPreviousData,
    retry: false,
  });

  const mutation = useMutation({
    mutationFn: (run: () => Promise<void>) => run(),
    onMutate: () => setActionError(null),
    onError: (error) => {
      const key = actionErrorKey(error);
      setActionError(key);
      if (key === "EVENTS.ERROR_FORBIDDEN") setDenied(true);
    },
    onSettled: () => queryClient.invalidateQueries({ queryKey: EVENTS_KEY }),
  });

  const act = (run: () => Promise<void>) => mutation.mutateAsync(run).catch(() => undefined);
  const total = list.data?.total ?? 0;
  const lastPage = Math.max(1, Math.ceil(total / EVENTS_PAGE_SIZE));

  return {
    data: list.data,
    isLoading: list.isLoading,
    isError: list.isError,
    refresh: () => list.refetch(),
    page,
    hasPrevious: page > 1,
    hasNext: page < lastPage,
    previous: () => setPage((current) => Math.max(1, current - 1)),
    next: () => setPage((current) => Math.min(lastPage, current + 1)),
    firstPage: () => setPage(1),
    busy: mutation.isPending,
    actionError,
    denied: denied || !canManage,
    readOnly: !canManage,
    replay: (id: string) => act(() => eventsService.replay(id)),
    remove: (id: string) => act(() => eventsService.remove(id)),
    clearFailed: async () => {
      await act(() => eventsService.clearFailed());
      setPage(1);
    },
  };
};

/** One event's timeline; none without an id. */
export const useEventTimeline = (eventId: string | null) =>
  useQuery({
    queryKey: [...EVENTS_KEY, "one", eventId],
    queryFn: () => eventsService.get(eventId ?? ""),
    enabled: !!eventId,
    retry: false,
  });

/** Failed events of the last 7 days (the dashboard note); 0 while unknown or when the call fails. */
export const useFailedEventCount = (options: { refetchInterval?: number } = {}) => {
  const query = useQuery({
    queryKey: [...EVENTS_KEY, "failed-count"],
    queryFn: () => eventsService.list(FAILED_FILTER, 1, 1),
    retry: false,
    ...options,
  });
  return query.data?.failed ?? 0;
};
