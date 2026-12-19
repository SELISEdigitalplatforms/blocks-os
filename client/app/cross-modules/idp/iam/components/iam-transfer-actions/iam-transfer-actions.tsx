import { useT } from "@seliseblocks/genesis-os";
import {
  createTransferAreaApi,
  DATA_TRANSFER_MODULE,
  TransferActions,
} from "@/components/data-transfer";
import { api } from "@/lib/http-client";

/** IAM roles and permissions on the shared flow (story #258): `/api/os/IamTransfer/*`. */
export const iamTransferApi = createTransferAreaApi(api.os, "/IamTransfer");

/** Import and Export of the roles and permissions, for the Roles and Permissions page headers. */
export const IamTransferActions = () => {
  const { t } = useT(DATA_TRANSFER_MODULE);
  return <TransferActions api={iamTransferApi} importTitle={t("IMPORT.TITLE.iam")} />;
};
