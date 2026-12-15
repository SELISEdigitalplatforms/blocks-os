import { useMutation, useQuery } from "@tanstack/react-query";
import { useProjectStore } from "@seliseblocks/genesis-os";
import { FUNCTION_APP_QUERY_KEY } from "@/modules/logic/function-app/constants/function-app.constant";
import { functionBeService } from "@/modules/logic/function-app/services/function-be.service";
import { functionCallService, type IFunctionCallRequest } from "@/modules/logic/function-app/services/function-call.service";

/** How long the log tail of a call is followed (the service keeps it for 15 min; a run ends well before). */
export const TAIL_FOLLOW_MS = 30_000;

export interface ICallInput {
  method: string;
  /** Path after `/api/fn`, e.g. `/orders?limit=5`. */
  path: string;
  body?: string;
  headers?: Record<string, string>;
}

/** A real call of a deployed function, as its caller makes it (the tenant's key; optional Authorization header). */
export const useFunctionCall = () => {
  const tenantKey = useProjectStore().selectedProject?.tenantId ?? "";
  return useMutation({
    mutationFn: (input: ICallInput) => {
      const request: IFunctionCallRequest = { ...input, tenantKey };
      return functionCallService.callFunction(request);
    },
  });
};

/**
 * The run record and log lines of one call, followed every second until the run is reported (or 30 s passed).
 * `startedAt` is when the call was sent.
 */
export const useRunTail = (requestId: string | null | undefined, startedAt: number | null) =>
  useQuery({
    queryKey: [FUNCTION_APP_QUERY_KEY, "tail", requestId],
    queryFn: () => functionBeService.getRunTail(requestId as string, 0),
    enabled: !!requestId,
    refetchInterval: (query) => {
      if (query.state.data?.run) return false;
      return startedAt !== null && query.state.dataUpdatedAt - startedAt > TAIL_FOLLOW_MS ? false : 1_000;
    },
  });

/** A pretty-printed JSON text, or the text as it was. */
export const prettyJson = (text: string) => {
  try {
    return JSON.stringify(JSON.parse(text), null, 2);
  } catch {
    return text;
  }
};
