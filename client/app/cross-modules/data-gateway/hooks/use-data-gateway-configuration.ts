import { useCallback, useEffect, useRef, useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useProjectStore } from "@seliseblocks/genesis-os";
import {
  AtomicBatchAvailability,
  toAtomicBatchAvailability,
} from "../models/data-gateway.model";
import { dataGatewayService } from "../services/data-gateway.service";

// There is at most one configuration, resolved from whichever tenant is ambient on the request -
// the query itself takes no project key. `tenantId` is included only in the query key, purely so
// switching the selected project busts the cache instead of serving the previous project's data.
export const useGetDataGatewayConfiguration = () => {
  const tenantId = useProjectStore().selectedProject?.tenantId || "";
  return useQuery({
    queryKey: ["data-gateway", "configuration", "get", tenantId],
    queryFn: () => dataGatewayService.configuration.get(),
  });
};

export const useSaveDataGatewayConfiguration = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["data-gateway", "configuration", "save"],
    mutationFn: dataGatewayService.configuration.save,
    onSuccess: (data) => {
      if (data.isSuccess)
        queryClient.invalidateQueries({ queryKey: ["data-gateway", "configuration", "get"] });
    },
  });
};

/** What the data-source page shows about all-or-nothing batches: `checking` while the call is out. */
export type AtomicBatchAvailabilityState = "checking" | AtomicBatchAvailability;

/**
 * The all-or-nothing batch check the data-source page runs after a successful "My data sources" save. `check` shows
 * `checking` and then the answer; any failure is `unknown`. `clear` hides it. Only the latest check may set the
 * state, so an answer that arrives after a clear or a newer check is dropped. It never throws.
 */
export const useAtomicBatchAvailability = () => {
  const [state, setState] = useState<AtomicBatchAvailabilityState | null>(null);
  const latest = useRef(0);

  // A late answer after unmount must not set state.
  useEffect(() => {
    const ref = latest;
    return () => {
      ref.current += 1;
    };
  }, []);

  const check = useCallback(() => {
    latest.current += 1;
    const run = latest.current;
    setState("checking");
    // Not awaited on purpose: the save never waits for the check, and the chain cannot reject.
    void dataGatewayService.configuration
      .getAtomicBatchAvailability()
      .then(toAtomicBatchAvailability, (): AtomicBatchAvailability => "unknown")
      .then((availability) => {
        if (latest.current === run) setState(availability);
      });
  }, []);

  const clear = useCallback(() => {
    latest.current += 1;
    setState(null);
  }, []);

  return { state, check, clear };
};
