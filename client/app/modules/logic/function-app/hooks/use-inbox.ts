import { useState } from "react";
import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { GROWTH, isGrowing } from "@/modules/logic/function-app/components/events/inbox-model";
import { FUNCTION_APP_QUERY_KEY } from "@/modules/logic/function-app/constants/function-app.constant";
import { EVENTS_KEY } from "@/modules/logic/function-app/hooks/use-events";
import { useManageAccess } from "@/modules/logic/function-app/hooks/use-manage-access";
import { inboxService } from "@/modules/logic/function-app/services/inbox.service";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";

export const INBOX_KEY = [FUNCTION_APP_QUERY_KEY, "inbox"];
/** Gentle polling: every 10 s while the tab is shown, every 30 s while the service does not answer. */
export const INBOX_POLL_MS = 10_000;
export const INBOX_POLL_ERROR_MS = 30_000;

/** The text key for a refused action; the answer's own words are not shown. */
export const inboxActionErrorKey = (error: unknown): string => {
  const { status } = errorInfo(error);
  if (status === 403) return "INBOX.ERROR_FORBIDDEN";
  if (status === 404) return "INBOX.ERROR_GONE";
  return "INBOX.ERROR_ACTION";
};

/**
 * The overview query, shared by every reader (the Events tab, the activity bar badge, the status bar), so they show the
 * same numbers from one request. Polling stops while the browser tab is hidden (react-query's default).
 */
export const inboxQuery = (functionId: string) => ({
  queryKey: [...INBOX_KEY, functionId],
  queryFn: () => inboxService.overview(functionId),
  refetchInterval: (query: { state: { status: string } }) => (query.state.status === "error" ? INBOX_POLL_ERROR_MS : INBOX_POLL_MS),
  retry: false,
});

/** Why the numbers are not shown: no right to read them, or the service does not answer. */
export type InboxProblem = "denied" | "unavailable" | null;

/**
 * The Inbox of the project (or one function when `functionId` is set), polled gently. Resume, Retry and Delete refresh
 * the numbers and the events list after they end, success or not (an item may have changed or gone meanwhile; a 404 is
 * "already gone", not a failure). `denied` turns true after a 403, so the lists stop offering the actions.
 */
export const useInbox = (functionId: string) => {
  const queryClient = useQueryClient();
  const [samples, setSamples] = useState<{ functionId: string; at: number; values: number[] }>({ functionId: "", at: 0, values: [] });
  const [actionError, setActionError] = useState<string | null>(null);
  const [denied, setDenied] = useState(false);
  const { canManage } = useManageAccess();

  const overview = useQuery({ ...inboxQuery(functionId), placeholderData: keepPreviousData });

  // One sample per answer (whoever asked for it: this list, the badge or the status bar), for the "keeps growing" notice.
  const answer = overview.isPlaceholderData ? undefined : overview.data;
  const answeredAt = overview.dataUpdatedAt;
  if (answer && (answeredAt !== samples.at || functionId !== samples.functionId)) {
    setSamples({
      functionId,
      at: answeredAt,
      values: [...(samples.functionId === functionId ? samples.values : []), answer.counts.queued.count].slice(-GROWTH.SAMPLES),
    });
  }

  const mutation = useMutation({
    mutationFn: (run: () => Promise<void>) => run(),
    onMutate: () => setActionError(null),
    onError: (error) => {
      const key = inboxActionErrorKey(error);
      setActionError(key);
      if (key === "INBOX.ERROR_FORBIDDEN") setDenied(true);
    },
    onSettled: () => Promise.all([queryClient.invalidateQueries({ queryKey: INBOX_KEY }), queryClient.invalidateQueries({ queryKey: EVENTS_KEY })]),
  });
  const act = (run: () => Promise<void>) => mutation.mutateAsync(run).catch(() => undefined);

  const status = errorInfo(overview.error).status;
  let problem: InboxProblem = null;
  if (overview.isError) problem = status === 403 ? "denied" : "unavailable";

  return {
    data: overview.data,
    isLoading: overview.isLoading,
    problem,
    refresh: () => overview.refetch(),
    growing: samples.functionId === functionId && isGrowing(samples.values),
    busy: mutation.isPending,
    actionError,
    denied: denied || !canManage,
    readOnly: !canManage,
    resumeParked: (eventId: string) => act(() => inboxService.resumeParked(eventId)),
    deleteParked: (eventId: string) => act(() => inboxService.deleteParked(eventId)),
    retryDeadSend: (id: string) => act(() => inboxService.retryDeadSend(id)),
    deleteDeadSend: (id: string) => act(() => inboxService.deleteDeadSend(id)),
  };
};
