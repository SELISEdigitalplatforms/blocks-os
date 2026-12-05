import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { FUNCTION_APP_QUERY_KEY } from "@/modules/logic/function-app/constants/function-app.constant";
import { SETTINGS_QUERY_KEY } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";

const STATUS_KEY = [FUNCTION_APP_QUERY_KEY, "config-status"];

/** Set / not set of the config names and secrets a function reads (never their values). */
export const useConfigStatus = (names: readonly string[], secrets: readonly string[]) =>
  useQuery({
    queryKey: [...STATUS_KEY, names.join(","), secrets.join(",")],
    queryFn: () => functionAppService.getConfigStatus(names, secrets),
    enabled: names.length + secrets.length > 0,
    staleTime: 10_000,
  });

/** Saves one config value (same for all functions), then reads the status again. */
export const useSetConfigValue = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ key, value }: { key: string; value: string }) => functionAppService.setConfigValue(key, value),
    onSuccess: (settings) => queryClient.setQueryData(SETTINGS_QUERY_KEY, settings),
    onSettled: () => queryClient.invalidateQueries({ queryKey: STATUS_KEY }),
  });
};

/**
 * Adds a secret name to the tenant's allow list (`secretNames`), then reads the status again. The list is read fresh
 * first so a name added elsewhere a moment ago is kept; the update replaces the whole list.
 */
export const useAllowSecret = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async (name: string) => {
      const current = await functionAppService.getSettings();
      if (current.secretNames.includes(name)) return current;
      return functionAppService.updateSettings({ secretNames: [...current.secretNames, name] });
    },
    onSuccess: (settings) => queryClient.setQueryData(SETTINGS_QUERY_KEY, settings),
    onSettled: () => queryClient.invalidateQueries({ queryKey: STATUS_KEY }),
  });
};
