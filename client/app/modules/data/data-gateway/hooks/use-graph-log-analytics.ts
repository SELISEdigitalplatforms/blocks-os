import { useQuery } from "@tanstack/react-query";
import { useProjectStore } from "@seliseblocks/genesis-os";
import { graphLogService } from "@/modules/data/data-gateway/services/graph-log.service";
import { GraphLogGranularity } from "@/modules/data/data-gateway/models/graph-log-analytics";
import { GraphLogTransport } from "@/modules/data/data-gateway/models/graph-log-history";

export const useGraphLogAnalytics = (
  from: string | undefined,
  to: string | undefined,
  granularity: GraphLogGranularity,
  utcOffsetMinutes: number,
  includeBlocksConsole: boolean,
  enabled = true,
  transport?: GraphLogTransport,
) => {
  const projectKey = useProjectStore().selectedProject?.tenantId || "";

  return useQuery({
    queryKey: [
      "graph-log-analytics",
      from,
      to,
      granularity,
      utcOffsetMinutes,
      includeBlocksConsole,
      transport,
      projectKey,
    ],
    queryFn: () =>
      graphLogService.getAnalytics({
        from,
        to,
        granularity,
        utcOffsetMinutes,
        includeBlocksConsole,
        transport,
      }),
    enabled: Boolean(from && to && enabled),
  });
};
