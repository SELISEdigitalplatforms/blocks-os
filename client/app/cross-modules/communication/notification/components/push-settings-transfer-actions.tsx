import { useT } from "@seliseblocks/genesis-os";
import {
  createTransferAreaApi,
  DATA_TRANSFER_MODULE,
  TransferActions,
} from "@/components/data-transfer";
import { api } from "@/lib/http-client";

/** Push settings on the shared flow (story #258): `/api/os/PushSettingsTransfer/*`. */
export const pushSettingsTransferApi = createTransferAreaApi(api.os, "/PushSettingsTransfer");

/** Import and Export of the push settings, for the Push settings page header. */
export const PushSettingsTransferActions = ({ canExport }: Readonly<{ canExport: boolean }>) => {
  const { t } = useT(DATA_TRANSFER_MODULE);
  return (
    <TransferActions
      api={pushSettingsTransferApi}
      importTitle={t("IMPORT.TITLE.push-settings")}
      canExport={canExport}
    />
  );
};
