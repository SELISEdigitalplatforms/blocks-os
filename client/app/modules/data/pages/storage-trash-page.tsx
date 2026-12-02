import { DataGatewayFrame } from "@/modules/data/components/data-gateway-frame";
import { Trash } from "@/modules/data/storage/pages/trash/trash";
import { useT } from "@seliseblocks/genesis-os/i18n";

const StorageTrashPage = () => {
  const { t } = useT("data.console");
  return (
    <DataGatewayFrame title={t("STORAGE_TRASH_PAGE.TRASH")}>
      <Trash />
    </DataGatewayFrame>
  );
};

export default StorageTrashPage;
