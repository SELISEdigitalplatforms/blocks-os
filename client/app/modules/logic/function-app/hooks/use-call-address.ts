import { useProjectStore } from "@seliseblocks/genesis-os";
import { getProxyPublicHost } from "@/modules/logic/proxy/constants/proxy.constant";
import { FUNCTION_CALL_PREFIX } from "@/modules/logic/function-app/constants/function-app.constant";

/** The address callers use: the public API host, `/api/fn` and the route (or the function id). */
export const useCallAddress = (path: string) => {
  const project = useProjectStore().selectedProject;
  return `${getProxyPublicHost(project)}${FUNCTION_CALL_PREFIX}${path}`;
};
