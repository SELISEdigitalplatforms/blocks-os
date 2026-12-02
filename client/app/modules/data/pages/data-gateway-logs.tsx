import { EndpointChip } from "@/modules/data/data-gateway/components/page-bar/endpoint-chip";
import { DataGatewayFrame } from "@/modules/data/components/data-gateway-frame";
import { DataServiceLogs } from "@/modules/data/data-gateway/pages/logs";

const DataGatewayLogsPage = () => {
  return (
    <DataGatewayFrame titleSuffix={<EndpointChip />}>
      <DataServiceLogs />
    </DataGatewayFrame>
  );
};

export default DataGatewayLogsPage;
