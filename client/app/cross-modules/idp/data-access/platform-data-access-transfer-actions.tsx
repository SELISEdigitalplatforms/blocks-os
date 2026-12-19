import { useT } from "@seliseblocks/genesis-os";
import {
  createTransferAreaApi,
  DATA_TRANSFER_MODULE,
  TransferActions,
} from "@/components/data-transfer";
import { api } from "@/lib/http-client";

/** Platform data access on the shared flow (story #258): `/api/os/PlatformDataAccessTransfer/*`. */
export const platformDataAccessTransferApi = createTransferAreaApi(
  api.os,
  "/PlatformDataAccessTransfer",
);

type Props = {
  /** False while the schemas load or when there are none. */
  canExport: boolean;
};

/** Import and Export of the platform schemas' access levels and policies, for the Data Access page header. */
export const PlatformDataAccessTransferActions = ({ canExport }: Props) => {
  const { t } = useT(DATA_TRANSFER_MODULE);
  return (
    <TransferActions
      api={platformDataAccessTransferApi}
      importTitle={t("IMPORT.TITLE.platform-data-access")}
      canExport={canExport}
    />
  );
};
