import { useT } from "@seliseblocks/genesis-os";
import {
  createTransferAreaApi,
  DATA_TRANSFER_MODULE,
  TransferActions,
} from "@/components/data-transfer";
import { api } from "@/lib/http-client";

/** Integration connections on the shared flow (story #258), export only: `/api/os/IntegrationTransfer/Export`. */
export const integrationTransferApi = createTransferAreaApi(api.os, "/IntegrationTransfer");

type Props = {
  /** False when there are no connections. */
  canExport: boolean;
  /** The connection ids ticked in the list: exported instead of all. */
  selectedIds?: string[];
  /** Clears the ticks after the export starts. */
  onExported?: () => void;
};

/** Export of the connections (never their credentials), for the Integration page header. */
export const IntegrationTransferActions = ({ canExport, selectedIds, onExported }: Props) => {
  const { t } = useT(DATA_TRANSFER_MODULE);
  return (
    <TransferActions
      api={integrationTransferApi}
      importTitle={t("AREA.integrations")}
      canExport={canExport}
      selectedIds={selectedIds}
      onExported={onExported}
      exportOnly
    />
  );
};
