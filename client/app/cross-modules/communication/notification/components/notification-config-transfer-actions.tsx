import { useProjectStore, useT } from "@seliseblocks/genesis-os";
import {
  createTransferAreaApi,
  createTransferSelection,
  DATA_TRANSFER_MODULE,
  TransferActions,
} from "@/components/data-transfer";
import { api } from "@/lib/http-client";
import { useGetNotificationConfigs } from "../hooks/use-notification-config";
import { useNotificationConfigsFilterQueryParams } from "./notification-configs-filter-toolbar";

/** Notification configurations on the shared flow (story #258): `/api/os/NotificationConfigTransfer/*`. */
export const notificationConfigTransferApi = createTransferAreaApi(
  api.os,
  "/NotificationConfigTransfer",
);

/** The configurations ticked in the list, for the header's Export. */
export const useNotificationConfigExportSelection = createTransferSelection();

/**
 * Import and Export of the notification configurations, for the Notification page header. It shares the list
 * page's query, so this adds no request.
 */
export const NotificationConfigTransferActions = () => {
  const { t } = useT(DATA_TRANSFER_MODULE);
  const { ids, setIds } = useNotificationConfigExportSelection();
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  const { queryParams } = useNotificationConfigsFilterQueryParams();
  const { data, isLoading } = useGetNotificationConfigs({
    projectKey: tenantId,
    page: queryParams.notificationPage,
    pageSize: queryParams.notificationPageSize,
    searchText: queryParams.notificationSearch || undefined,
  });
  return (
    <TransferActions
      api={notificationConfigTransferApi}
      importTitle={t("IMPORT.TITLE.notification-config")}
      canExport={!isLoading && (data?.totalCount ?? 0) > 0}
      selectedIds={[...ids]}
      onExported={() => setIds(new Set())}
    />
  );
};
