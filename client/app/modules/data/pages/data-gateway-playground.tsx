import { EndpointChip } from "@/modules/data/data-gateway/components/page-bar/endpoint-chip";
import { DataGatewayFrame } from "@/modules/data/components/data-gateway-frame";
import { Suspense, lazy } from "react";
import { useT } from "@seliseblocks/genesis-os/i18n";

const GraphQLPlayground = lazy(async () => {
  const m = await import("@/modules/data/data-gateway/components/graphql-playground");
  return { default: m.GraphQLPlayground };
});

const DataGatewayPlaygroundPage = () => {
  const { t } = useT("data.console");
  return (
    <DataGatewayFrame titleSuffix={<EndpointChip />} fill>
      <Suspense
        fallback={
          <div className="flex h-[50vh] w-full items-center justify-center text-sm text-muted-foreground">
            {t("DATA_GATEWAY_PLAYGROUND.LOADING_PLAYGROUND")}
          </div>
        }
      >
        <GraphQLPlayground />
      </Suspense>
    </DataGatewayFrame>
  );
};

export default DataGatewayPlaygroundPage;
