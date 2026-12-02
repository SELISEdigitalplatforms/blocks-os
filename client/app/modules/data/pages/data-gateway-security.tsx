import { EndpointChip } from "@/modules/data/data-gateway/components/page-bar/endpoint-chip";
import { DataGatewayFrame } from "@/modules/data/components/data-gateway-frame";
import { SecurityLanding } from "@/modules/data/data-gateway/components/security-and-performance/security-landing";

const DataGatewaySecurityPage = () => {
  return (
    <DataGatewayFrame titleSuffix={<EndpointChip />} fill>
      <SecurityLanding />
    </DataGatewayFrame>
  );
};

export default DataGatewaySecurityPage;
