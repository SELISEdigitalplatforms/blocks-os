import { useT } from "@seliseblocks/genesis-os";
import {
  createTransferAreaApi,
  DATA_TRANSFER_MODULE,
  TransferActions,
} from "@/components/data-transfer";
import { api } from "@/lib/http-client";
import { useGetWebhooks } from "../hooks/use-webhooks";

/** Webhooks on the shared flow (story #258): `/api/os/WebhookTransfer/*`. */
export const webhookTransferApi = createTransferAreaApi(api.os, "/WebhookTransfer");

/** Import and Export of the webhooks, for the Webhooks page header. It shares the list page's query, so this adds no request. */
export const WebhookTransferActions = () => {
  const { t } = useT(DATA_TRANSFER_MODULE);
  const { data, isLoading } = useGetWebhooks();
  return (
    <TransferActions
      api={webhookTransferApi}
      importTitle={t("IMPORT.TITLE.webhooks")}
      canExport={!isLoading && (data?.length ?? 0) > 0}
    />
  );
};
