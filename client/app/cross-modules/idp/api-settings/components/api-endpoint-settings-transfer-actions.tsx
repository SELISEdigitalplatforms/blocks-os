import { useT } from "@seliseblocks/genesis-os";
import {
  createTransferAreaApi,
  DATA_TRANSFER_MODULE,
  TransferActions,
} from "@/components/data-transfer";
import { api } from "@/lib/http-client";

/** API endpoint settings on the shared flow (story #258), update only: `/api/os/ApiEndpointSettingsTransfer/*`. */
export const apiEndpointSettingsTransferApi = createTransferAreaApi(
  api.os,
  "/ApiEndpointSettingsTransfer",
);

type Props = {
  /** The endpoints ticked on the page: exported instead of all. */
  selectedIds: string[];
  canExport: boolean;
  onExported?: () => void;
};

/** Import and Export of the captcha and MFA switches, for the API settings page header. */
export const ApiEndpointSettingsTransferActions = ({
  selectedIds,
  canExport,
  onExported,
}: Readonly<Props>) => {
  const { t } = useT(DATA_TRANSFER_MODULE);
  return (
    <TransferActions
      api={apiEndpointSettingsTransferApi}
      importTitle={t("IMPORT.TITLE.api-endpoint-settings")}
      selectedIds={selectedIds}
      canExport={canExport}
      onExported={onExported}
    />
  );
};
