import { useQuery } from "@tanstack/react-query";
import { FUNCTION_APP_QUERY_KEY } from "@/modules/logic/function-app/constants/function-app.constant";
import { limitsService } from "@/modules/logic/function-app/services/limits.service";

export const LIMITS_QUERY_KEY = [FUNCTION_APP_QUERY_KEY, "limits"];

/** Limits change only by hand on the platform side: read once per session; the Limits page reads again when it opens. */
const LIMITS_STALE_MS = 60 * 60_000;

const limitsQuery = { queryKey: LIMITS_QUERY_KEY, queryFn: limitsService.getLimits, staleTime: LIMITS_STALE_MS, retry: 1 };

/** The selected project's plan and limits (shared by the page, the storage notices and the hints). */
export const useProjectLimits = () => useQuery(limitsQuery);

/** The same data, read again each time the caller mounts (the Limits page). */
export const useFreshProjectLimits = () => useQuery({ ...limitsQuery, refetchOnMount: "always" });
