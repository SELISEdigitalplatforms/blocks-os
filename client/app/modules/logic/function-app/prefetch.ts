import { getQueryClient } from "@/providers/query-provider";
import { deploysQueryOptions } from "@/modules/logic/function-app/hooks/use-deploys";
import { settingsQueryOptions } from "@/modules/logic/function-app/hooks/use-function-app-settings";
import { workspaceQueryOptions } from "@/modules/logic/function-app/hooks/use-workspace";
import { fnRulesQueryOptions, sdkTypesQueryOptions } from "@/modules/logic/function-app/hooks/use-fn-rules";

/**
 * Starts the Functions page's requests while its chunks still load (the route calls this first), so the files, the
 * status, the deploys and the service's rules and SDK types arrive in parallel with the code instead of after it. A
 * failed request is not handled here: the page's own queries read it again and show the error state.
 */
export const prefetchFunctionsPage = () => {
  const client = getQueryClient();
  Promise.allSettled([
    client.query(workspaceQueryOptions()),
    client.query(settingsQueryOptions()),
    client.query(deploysQueryOptions(1)),
    client.query(deploysQueryOptions(10)),
    client.query(fnRulesQueryOptions()),
    client.query(sdkTypesQueryOptions()),
  ]).catch(() => undefined);
};
