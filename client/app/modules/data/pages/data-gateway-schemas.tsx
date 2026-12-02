import { EndpointChip } from "@/modules/data/data-gateway/components/page-bar/endpoint-chip";
import { DataGatewayFrame } from "@/modules/data/components/data-gateway-frame";
import { SchemaDetailsPage } from "@/modules/data/data-gateway/components/schema-details-page";

const DataGatewaySchemasPage = () => {
  return (
    <DataGatewayFrame titleSuffix={<EndpointChip />} fill>
      <SchemaDetailsPage />
    </DataGatewayFrame>
  );
};

export default DataGatewaySchemasPage;
