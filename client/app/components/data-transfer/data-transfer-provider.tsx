import { useCallback, useRef } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { useProjectStore, useT } from "@seliseblocks/genesis-os";
import { toast } from "@/hooks/use-toast";
import { storageService } from "@/cross-modules/storage/services/storage.service";
import { useNotificationListener } from "@/cross-modules/communication/hooks/use-notification-listener";
import {
  DATA_TRANSFER_MODULE,
  transferJobReasonText,
} from "@/components/data-transfer/transfer-job-reason-text";
import {
  TRANSFER_AREAS,
  type TransferArea,
  type TransferNotificationPayload,
  type TransferStatus,
} from "@/components/data-transfer/data-transfer.types";

type UnknownRecord = Record<string, unknown>;

const asRecord = (value: unknown): UnknownRecord | null => {
  if (typeof value === "string") {
    try {
      return asRecord(JSON.parse(value));
    } catch {
      return null;
    }
  }
  return value && typeof value === "object" && !Array.isArray(value)
    ? (value as UnknownRecord)
    : null;
};

const read = (source: UnknownRecord, key: string): unknown =>
  source[key] ?? source[key.charAt(0).toUpperCase() + key.slice(1)];

/**
 * Reads the payload of an `export-finished` / `import-finished` event (spec 6.7). genesis-os delivers it flat, or
 * as `denormalizedPayload` (object or JSON text) at the top or under `message`.
 */
export const readTransferNotification = (detail: unknown): TransferNotificationPayload | null => {
  const root = asRecord(detail);
  const message = asRecord(root?.message ?? root?.Message);
  const candidates = [root, message].flatMap((source) =>
    source ? [asRecord(read(source, "denormalizedPayload")), source] : [],
  );
  for (const candidate of candidates) {
    if (!candidate) continue;
    const payload = asRecord(candidate.Message) ?? candidate;
    const jobId = read(payload, "jobId");
    const projectKey = read(payload, "projectKey");
    const area = read(payload, "area") as TransferArea;
    const kind = read(payload, "kind");
    const status = read(payload, "status");
    const reasonCode = read(payload, "reasonCode");
    const fileId = read(payload, "fileId");
    if (
      typeof jobId === "string" &&
      typeof projectKey === "string" &&
      TRANSFER_AREAS.includes(area) &&
      (kind === "export" || kind === "import") &&
      typeof status === "string"
    ) {
      return {
        jobId,
        projectKey,
        area,
        kind,
        status: status as TransferStatus,
        reasonCode: typeof reasonCode === "string" ? reasonCode : null,
        fileId: typeof fileId === "string" && fileId ? fileId : null,
      };
    }
  }
  return null;
};

/** Downloads a Ready export file from project storage, as the schema export does. */
const downloadExportFile = async (fileId: string, projectKey: string): Promise<boolean> => {
  const file = await storageService.file.getFilesDownloadUrl({ fileId, projectKey });
  if (!file?.url) return false;
  const a = document.createElement("a");
  a.href = file.url;
  a.download = file.name?.trim() ?? "";
  document.body.appendChild(a);
  a.click();
  a.remove();
  return true;
};

/** The list queries an area's import adds to; they are reloaded when an import of the open project is done. */
const IMPORT_LIST_QUERY_KEYS: Partial<Record<TransferArea, readonly (readonly string[])[]>> = {
  workflow: [["workflows"]],
  scheduler: [["schedules"]],
  localization: [["get-languages"], ["get-language-modules"], ["language-modules"]],
  glossary: [["get-glossaries"]],
  "mail-template": [["email-templates"]],
  "notification-config": [["notification-configs"]],
  actions: [["actions", "gets"]],
  webhooks: [["webhooks", "gets"]],
  "push-settings": [["notification-push-settings"], ["notification-push-status"]],
  "api-endpoint-settings": [["api-settings-endpoints"]],
  "storage-config": [["storage", "configuration", "gets"]],
  "platform-data-access": [["platform-data-access-schemas"], ["platform-data-access-policies"]],
  iam: [["roles"], ["permissions"]],
};

/**
 * Turns the transfer notifications into toasts, downloads a Ready export of the open project, and reloads the
 * area's list after a Done import of the open project. Mounted once in
 * `main.tsx`; renders nothing.
 */
export function DataTransferProvider() {
  const { t } = useT(DATA_TRANSFER_MODULE);
  const queryClient = useQueryClient();
  // Jobs already handled: the same notification can be delivered more than once (genesis-os registered its socket
  // handler again on every config refetch), and a repeat must not download or toast again.
  const handledRef = useRef(new Set<string>());

  const onNotification = useCallback(
    (detail: unknown) => {
      const payload = readTransferNotification(detail);
      if (!payload) return;
      const { jobId, projectKey, area, kind, status, reasonCode, fileId } = payload;
      const handledKey = `${kind}:${jobId}:${status}`;
      if (handledRef.current.has(handledKey)) return;
      handledRef.current.add(handledKey);
      const failed = status === "Failed";
      const isExport = kind === "export";
      const reason = failed ? transferJobReasonText(reasonCode) : t(`AREA.${area}`);
      let title = isExport ? t("TOAST.EXPORT_READY") : t("TOAST.IMPORT_DONE");
      if (failed) title = isExport ? t("TOAST.EXPORT_FAILED") : t("TOAST.IMPORT_FAILED");
      const variant = failed ? "destructive" : "success";

      const { selectedProject, projects } = useProjectStore.getState();
      if (projectKey !== selectedProject?.tenantId) {
        const name = projects?.find((project) => project.tenantId === projectKey)?.name;
        const where = name ? t("TOAST.OTHER_PROJECT", { name }) : t("TOAST.OTHER_PROJECT_UNNAMED");
        toast({ title, description: `${reason} ${where}`, variant });
        return;
      }
      toast({ title, description: reason, variant });
      if (!isExport && status === "Done") {
        for (const listKey of IMPORT_LIST_QUERY_KEYS[area] ?? []) {
          void queryClient.invalidateQueries({ queryKey: [...listKey] });
        }
      }
      if (isExport && status === "Ready" && fileId) {
        downloadExportFile(fileId, projectKey)
          .catch(() => false)
          .then((downloaded) => {
            if (!downloaded) {
              toast({
                title: t("TOAST.DOWNLOAD_FAILED"),
                description: t("TOAST.DOWNLOAD_FAILED_DESCRIPTION"),
                variant: "destructive",
              });
            }
          });
      }
    },
    [t, queryClient],
  );

  useNotificationListener("export-finished", onNotification);
  useNotificationListener("import-finished", onNotification);

  return null;
}
