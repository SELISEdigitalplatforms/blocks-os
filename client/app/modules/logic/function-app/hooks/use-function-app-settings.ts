import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { FUNCTION_APP_QUERY_KEY } from "@/modules/logic/function-app/constants/function-app.constant";
import { functionAppService } from "@/modules/logic/function-app/services/function-app.service";
import type { FunctionAppRuntime, IUpdateSettingsPayload } from "@/modules/logic/function-app/types/function-app.types";

export const SETTINGS_QUERY_KEY = [FUNCTION_APP_QUERY_KEY, "settings"];

/** The tenant's Function App settings (runtime, config names, deployed commit). */
export const useFunctionAppSettings = (options?: { enabled?: boolean }) =>
  useQuery({
    queryKey: SETTINGS_QUERY_KEY,
    queryFn: () => functionAppService.getSettings(),
    staleTime: 10_000,
    enabled: options?.enabled ?? true,
  });

/**
 * Which functions screens the tenant gets. `pods` = the Function App screens; anything else — `old`, no settings
 * yet, or a failed read (older server, no read permission) — keeps the old screens, which work for every tenant.
 */
export const useFunctionRuntime = (): { runtime: FunctionAppRuntime | null; isLoading: boolean } => {
  const { data, isLoading, isError } = useFunctionAppSettings();
  if (isLoading) return { runtime: null, isLoading: true };
  if (isError || data?.runtime !== "pods") return { runtime: "old", isLoading: false };
  return { runtime: "pods", isLoading: false };
};

export const useUpdateFunctionAppSettings = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (payload: IUpdateSettingsPayload) => functionAppService.updateSettings(payload),
    onSuccess: (settings) => queryClient.setQueryData(SETTINGS_QUERY_KEY, settings),
  });
};

/** Dry run (report only) or the real migration; `switchRuntime` also moves the tenant to `pods`. */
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
