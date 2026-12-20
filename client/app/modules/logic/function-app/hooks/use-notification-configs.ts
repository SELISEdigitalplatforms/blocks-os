import { useQuery } from "@tanstack/react-query";
import { notificationConfigService } from "@/modules/logic/workflow/services/notification-config.service";

/** One key for every function-app read of the configurations (Uses page, deploy review). */
export const NOTIFICATION_CONFIGS_QUERY_KEY = ["function-app", "notification-configs"];

/** The project's notification configurations (name, built-in, disabled), for the names `ctx.notify` sends. */
export const useNotificationConfigs = (options?: { enabled?: boolean }) =>
  useQuery({
    queryKey: NOTIFICATION_CONFIGS_QUERY_KEY,
    queryFn: () => notificationConfigService.fetchConfigurations(),
    enabled: options?.enabled ?? true,
    staleTime: 30_000,
    retry: false,
  });
