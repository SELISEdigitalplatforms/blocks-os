import { useT } from "@seliseblocks/genesis-os";
import {
  createTransferAreaApi,
  DATA_TRANSFER_MODULE,
  TransferActions,
} from "@/components/data-transfer";
import { api } from "@/lib/http-client";
import { useGetActions } from "../hooks/use-actions";

/** Action switches on the shared flow (story #258): `/api/os/ActionTransfer/*`. */
export const actionTransferApi = createTransferAreaApi(api.os, "/ActionTransfer");

const FUNCTION_ACTION_PREFIX = "fn.";

/**
 * Import and Export of the action switches, for the Actions page header. Only actions with a switch on (and function
 * actions) are exported. It shares the list page's query, so this adds no request.
 */
export const ActionTransferActions = () => {
  const { t } = useT(DATA_TRANSFER_MODULE);
  const { data, isLoading } = useGetActions();
  const canExport =
    !isLoading &&
    (data ?? []).some(
      (action) =>
        action.workflow ||
        action.function ||
        action.webhook ||
        action.name.startsWith(FUNCTION_ACTION_PREFIX),
    );
  return (
    <TransferActions
      api={actionTransferApi}
      importTitle={t("IMPORT.TITLE.actions")}
      canExport={canExport}
    />
  );
};
