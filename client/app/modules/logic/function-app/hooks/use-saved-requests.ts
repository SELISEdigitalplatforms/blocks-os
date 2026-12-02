import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { FUNCTION_APP_QUERY_KEY } from "@/modules/logic/function-app/constants/function-app.constant";
import { playgroundService } from "@/modules/logic/function-app/services/playground.service";
import type { ISavedExample, ISavedRequestInput } from "@/modules/logic/function-app/types/playground.types";

export const SAVED_REQUESTS_KEY = [FUNCTION_APP_QUERY_KEY, "playground", "saved"];

/** The project's saved requests and folders (shared with the team). */
export const useSavedRequests = () =>
  useQuery({
    queryKey: SAVED_REQUESTS_KEY,
    queryFn: () => playgroundService.getSaved(),
    staleTime: 15_000,
  });

/** Every change reloads the list, so the team's latest versions show (and the next save has the right version). */
export const useSavedRequestActions = () => {
  const queryClient = useQueryClient();
  const onSettled = () => queryClient.invalidateQueries({ queryKey: SAVED_REQUESTS_KEY });
  const saveRequest = useMutation({
    mutationFn: ({ id, input, version }: { id: string | null; input: ISavedRequestInput; version: number | null }) =>
      id && version !== null ? playgroundService.updateRequest(id, input, version) : playgroundService.createRequest(input),
    onSettled,
  });
  const deleteRequest = useMutation({
    mutationFn: ({ id, version }: { id: string; version: number }) => playgroundService.deleteRequest(id, version),
    onSettled,
  });
  const addExample = useMutation({
    mutationFn: ({ id, example, version }: { id: string; example: ISavedExample; version: number }) => playgroundService.addExample(id, example, version),
    onSettled,
  });
  const createFolder = useMutation({ mutationFn: (name: string) => playgroundService.createFolder(name), onSettled });
  const deleteFolder = useMutation({
    mutationFn: ({ id, version }: { id: string; version: number }) => playgroundService.deleteFolder(id, version),
    onSettled,
  });
  return { saveRequest, deleteRequest, addExample, createFolder, deleteFolder };
};
