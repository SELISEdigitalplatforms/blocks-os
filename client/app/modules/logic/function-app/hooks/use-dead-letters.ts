import { useState } from "react";
import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { FUNCTION_APP_QUERY_KEY } from "@/modules/logic/function-app/constants/function-app.constant";
import { deadLetterService } from "@/modules/logic/function-app/services/dead-letter.service";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";

export const DEAD_LETTERS_KEY = [FUNCTION_APP_QUERY_KEY, "dead-letters"];
export const DEAD_LETTERS_PAGE_SIZE = 20;

/** The text key for a refused action; the answer's own words are not shown. */
export const actionErrorKey = (error: unknown): string => {
  const { status, code } = errorInfo(error);
  if (status === 403) return "FAILED_ITEMS.ERROR_FORBIDDEN";
  if (status === 409 || code === "FN_DLQ_NOT_REPLAYABLE") return "FAILED_ITEMS.ERROR_NOT_REPLAYABLE";
  if (status === 404) return "FAILED_ITEMS.ERROR_GONE";
  return "FAILED_ITEMS.ERROR_ACTION";
};

/**
 * Failed items of the project: one page at a time, newest first. Replay, delete and clear refresh the list after they
 * end, success or not (an item may be gone already). `denied` turns true after a 403, so the panel stops offering the
 * actions to a user without the manage right.
 */
export const useDeadLetters = () => {
  const queryClient = useQueryClient();
  const [page, setPage] = useState(1);
  const [actionError, setActionError] = useState<string | null>(null);
  const [denied, setDenied] = useState(false);

  const list = useQuery({
    queryKey: [...DEAD_LETTERS_KEY, page, DEAD_LETTERS_PAGE_SIZE],
    queryFn: () => deadLetterService.list(page, DEAD_LETTERS_PAGE_SIZE),
    placeholderData: keepPreviousData,
    retry: false,
  });

  const mutation = useMutation({
    mutationFn: (run: () => Promise<void>) => run(),
    onMutate: () => setActionError(null),
    onError: (error) => {
      const key = actionErrorKey(error);
      setActionError(key);
      if (key === "FAILED_ITEMS.ERROR_FORBIDDEN") setDenied(true);
    },
    onSettled: () => queryClient.invalidateQueries({ queryKey: DEAD_LETTERS_KEY }),
  });

  const act = (run: () => Promise<void>) => mutation.mutateAsync(run).catch(() => undefined);

  const total = list.data?.total ?? 0;
  const size = list.data?.size ?? DEAD_LETTERS_PAGE_SIZE;
  const lastPage = Math.max(1, Math.ceil(total / size));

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
    busy: mutation.isPending,
    actionError,
    denied,
    replay: (id: string) => act(() => deadLetterService.replay(id)),
    remove: (id: string) => act(() => deadLetterService.remove(id)),
    clear: async () => {
      await act(() => deadLetterService.clear());
      setPage(1);
    },
  };
};
