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
};

/** Export of the connections (never their credentials), for the Integration page header. */
export const IntegrationTransferActions = ({ canExport }: Props) => {
  const { t } = useT(DATA_TRANSFER_MODULE);
  return (
    <TransferActions
      api={integrationTransferApi}
      importTitle={t("AREA.integrations")}
      canExport={canExport}
      exportOnly
    />
  );
};
