import { queryOptions, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { FUNCTION_APP_QUERY_KEY } from "@/modules/logic/function-app/constants/function-app.constant";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import type { IUpdateSettingsPayload } from "@/modules/logic/function-app/types/function-app.types";

export const SETTINGS_QUERY_KEY = [FUNCTION_APP_QUERY_KEY, "settings"];

export const settingsQueryOptions = () =>
  queryOptions({
    queryKey: SETTINGS_QUERY_KEY,
    queryFn: () => functionAppService.getSettings(),
    staleTime: 10_000,
  });

/** The tenant's Function App settings (config names, deployed commit). */
export const useFunctionAppSettings = (options?: { enabled?: boolean }) =>
  useQuery({ ...settingsQueryOptions(), enabled: options?.enabled ?? true });

export const useUpdateFunctionAppSettings = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (payload: IUpdateSettingsPayload) => functionAppService.updateSettings(payload),
    onSuccess: (settings) => queryClient.setQueryData(SETTINGS_QUERY_KEY, settings),
  });
};

/** Dry run (report only) or the real one-time move; `switchRuntime` also issues the tenant logins. */
export const useMigrateFunctions = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ dryRun, switchRuntime }: { dryRun: boolean; switchRuntime?: boolean }) =>
      functionAppService.migrate(dryRun, switchRuntime),
    onSuccess: (report) => {
      if (!report.dryRun) return queryClient.invalidateQueries({ queryKey: [FUNCTION_APP_QUERY_KEY] });
      return undefined;
    },
  });
};
