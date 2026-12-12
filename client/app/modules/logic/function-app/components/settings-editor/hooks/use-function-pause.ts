import { useMutation, useQueryClient } from "@tanstack/react-query";
import { SETTINGS_QUERY_KEY } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { changeSettings } from "@/modules/logic/function-app/utils/settings-change";

/**
 * Pauses or resumes one function by changing the tenant's `pausedFunctions` list. The list is read fresh and written
 * with its version, so a function paused elsewhere meanwhile stays paused (see `changeSettings`). A function already in
 * the wanted state changes nothing (no write, no version bump).
 */
export const useSetFunctionPaused = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ functionId, paused }: { functionId: string; paused: boolean }) =>
      changeSettings((current) => {
        if (current.pausedFunctions.includes(functionId) === paused) return null;
        const next = paused ? [...current.pausedFunctions, functionId] : current.pausedFunctions.filter((id) => id !== functionId);
        return { pausedFunctions: next };
      }),
    onSuccess: (settings) => queryClient.setQueryData(SETTINGS_QUERY_KEY, settings),
  });
};
