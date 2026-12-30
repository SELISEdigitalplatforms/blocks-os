import { useT } from "@seliseblocks/genesis-os";
import {
  createTransferAreaApi,
  createTransferSelection,
  DATA_TRANSFER_MODULE,
  TransferActions,
} from "@/components/data-transfer";
import { api } from "@/lib/http-client";
import { useGetActions } from "../hooks/use-actions";

/** Action switches on the shared flow (story #258): `/api/os/ActionTransfer/*`. */
export const actionTransferApi = createTransferAreaApi(api.os, "/ActionTransfer");

/** The action names ticked in the list, for the header's Export. */
export const useActionExportSelection = createTransferSelection();

/**
 * Import and Export of the action switches, for the Actions page header. Every action is exported with its switches,
 * on or off. It shares the list page's query, so this adds no request.
 */
export const ActionTransferActions = () => {
  const { t } = useT(DATA_TRANSFER_MODULE);
  const { data, isLoading } = useGetActions();
  const canExport = !isLoading && (data?.length ?? 0) > 0;
  const { ids, setIds } = useActionExportSelection();
  // An action is exported by its name; a ticked name no longer listed is dropped.
  const selectedIds = (data ?? []).filter((action) => ids.has(action.name)).map((a) => a.name);
  return (
    <TransferActions
      api={actionTransferApi}
      importTitle={t("IMPORT.TITLE.actions")}
      canExport={canExport}
      selectedIds={selectedIds}
      onExported={() => setIds(new Set())}
    />
  );
};
