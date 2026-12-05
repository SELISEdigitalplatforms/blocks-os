import { useMutation, useQueryClient } from "@tanstack/react-query";
import { SETTINGS_QUERY_KEY } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";

/**
 * Pauses or resumes one function by changing the tenant's `pausedFunctions` list. The list is read fresh first so a
 * function paused elsewhere a moment ago stays paused; the update replaces the whole list. A function already in the
 * wanted state changes nothing (no write, no version bump).
 */
export const useSetFunctionPaused = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async ({ functionId, paused }: { functionId: string; paused: boolean }) => {
      const current = await functionAppService.getSettings();
      if (current.pausedFunctions.includes(functionId) === paused) return current;
      const next = paused
        ? [...current.pausedFunctions, functionId]
        : current.pausedFunctions.filter((id) => id !== functionId);
      return functionAppService.updateSettings({ pausedFunctions: next });
    },
    onSuccess: (settings) => queryClient.setQueryData(SETTINGS_QUERY_KEY, settings),
  });
};
