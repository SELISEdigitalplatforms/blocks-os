import { DataGatewayFrame } from "@/modules/data/components/data-gateway-frame";
import { StorageContentsWrapper } from "@/modules/data/storage/pages/storage/storage-contents";

const StoragePage = () => {
  return (
    <DataGatewayFrame>
      <StorageContentsWrapper />
    </DataGatewayFrame>
  );
};

export default StoragePage;
