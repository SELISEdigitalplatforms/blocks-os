import { useT } from "@seliseblocks/genesis-os";
import {
  createTransferAreaApi,
  DATA_TRANSFER_MODULE,
  TransferActions,
} from "@/components/data-transfer";
import { api } from "@/lib/http-client";

/** Storage configurations on the shared flow (story #258): `/api/os/StorageConfigTransfer/*`. */
export const storageConfigTransferApi = createTransferAreaApi(api.os, "/StorageConfigTransfer");

/** Import and Export of the storage configurations, for the Storage page toolbar. */
export const StorageConfigTransferActions = ({ canExport }: Readonly<{ canExport: boolean }>) => {
  const { t } = useT(DATA_TRANSFER_MODULE);
  return (
    <TransferActions
      api={storageConfigTransferApi}
      importTitle={t("IMPORT.TITLE.storage-config")}
      canExport={canExport}
    />
  );
};
