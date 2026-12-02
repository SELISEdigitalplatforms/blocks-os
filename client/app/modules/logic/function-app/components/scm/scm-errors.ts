import { tStatic } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { isOffline, StaleDraftError } from "@/modules/logic/function-app/components/scm/scm-logic";
import { errorInfo } from "@/modules/logic/function-app/utils/errors";

/**
 * A plain message for a failed source control call: changed twice while it ran, no connection, the server's own safe
 * message, or the action's fallback text.
 */
export const scmErrorMessage = (error: unknown, fallback: string) => {
  if (error instanceof StaleDraftError) return tStatic(FUNCTION_APP_MODULE, "SCM.STALE");
  if (isOffline(error)) return tStatic(FUNCTION_APP_MODULE, "SCM.OFFLINE");
  return errorInfo(error).message ?? fallback;
};
