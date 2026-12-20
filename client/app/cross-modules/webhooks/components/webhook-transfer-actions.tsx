import { useT } from "@seliseblocks/genesis-os";
import {
  createTransferAreaApi,
  createTransferSelection,
  DATA_TRANSFER_MODULE,
  TransferActions,
} from "@/components/data-transfer";
import { api } from "@/lib/http-client";
import { useGetWebhooks } from "../hooks/use-webhooks";

/** Webhooks on the shared flow (story #258): `/api/os/WebhookTransfer/*`. */
export const webhookTransferApi = createTransferAreaApi(api.os, "/WebhookTransfer");

/** The webhooks ticked in the list, for the header's Export. */
export const useWebhookExportSelection = createTransferSelection();

/** Import and Export of the webhooks, for the Webhooks page header. It shares the list page's query, so this adds no request. */
export const WebhookTransferActions = () => {
  const { t } = useT(DATA_TRANSFER_MODULE);
  const { data, isLoading } = useGetWebhooks();
  const { ids, setIds } = useWebhookExportSelection();
  // A ticked webhook that was deleted is no longer exported.
  const selectedIds = (data ?? []).filter((webhook) => ids.has(webhook.id)).map((w) => w.id);
  return (
    <TransferActions
      api={webhookTransferApi}
      importTitle={t("IMPORT.TITLE.webhooks")}
      canExport={!isLoading && (data?.length ?? 0) > 0}
      selectedIds={selectedIds}
      onExported={() => setIds(new Set())}
    />
  );
};
