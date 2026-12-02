import { DataGatewayFrame } from "@/modules/data/components/data-gateway-frame";
import { StorageSearch } from "@/modules/data/storage/pages/search/search";
import { useT } from "@seliseblocks/genesis-os/i18n";

const StorageSearchPage = () => {
  const { t } = useT("data.console");
  return (
    <DataGatewayFrame title={t("STORAGE_SEARCH_PAGE.SEARCH_STORAGE")}>
      <StorageSearch />
    </DataGatewayFrame>
  );
};

export default StorageSearchPage;
