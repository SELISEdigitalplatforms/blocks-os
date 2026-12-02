import { EndpointChip } from "@/modules/data/data-gateway/components/page-bar/endpoint-chip";
import { DataGatewayFrame } from "@/modules/data/components/data-gateway-frame";
import { GraphAnalytics } from "@/modules/data/data-gateway/pages/graph-analytics";

const DataGatewayAnalyticsPage = () => {
  return (
    <DataGatewayFrame titleSuffix={<EndpointChip />}>
      <GraphAnalytics />
    </DataGatewayFrame>
  );
};

export default DataGatewayAnalyticsPage;
