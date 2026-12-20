import { useMemo } from "react";
import { useT } from "@seliseblocks/genesis-os";
import {
  createTransferAreaApi,
  createTransferSelection,
  DATA_TRANSFER_MODULE,
  TransferActions,
} from "@/components/data-transfer";
import { api } from "@/lib/http-client";

/** IAM roles and permissions on the shared flow (story #258): `/api/os/IamTransfer/*`. */
export const iamTransferApi = createTransferAreaApi(api.os, "/IamTransfer");

/** The roles or permissions ticked for Export: the list ticks them, the layout header exports them. */
export const useIamTransferSelection = createTransferSelection();

/** Clears the ticked roles or permissions (after an export, or when their list closes). */
export const clearIamTransferSelection = () => useIamTransferSelection.getState().setIds(new Set());

/** Import and Export of the roles and permissions, for the Roles and Permissions page headers. */
export const IamTransferActions = () => {
  const { t } = useT(DATA_TRANSFER_MODULE);
  const ids = useIamTransferSelection((state) => state.ids);
  const selectedIds = useMemo(() => [...ids], [ids]);
  return (
    <TransferActions
      api={iamTransferApi}
      importTitle={t("IMPORT.TITLE.iam")}
      selectedIds={selectedIds}
      onExported={clearIamTransferSelection}
    />
  );
};
