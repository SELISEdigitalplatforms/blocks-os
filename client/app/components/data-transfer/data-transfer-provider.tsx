import { useCallback } from "react";
import { useProjectStore, useT } from "@seliseblocks/genesis-os";
import { toast } from "@/hooks/use-toast";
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
      };
    }
  }
  return null;
};

/** Turns the transfer notifications into toasts. Mounted once in `main.tsx`; renders nothing. */
export function DataTransferProvider() {
  const { t } = useT(DATA_TRANSFER_MODULE);

  const onNotification = useCallback(
    (detail: unknown) => {
      const payload = readTransferNotification(detail);
      if (!payload) return;
      const { projectKey, area, kind, status, reasonCode } = payload;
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
    },
    [t],
  );

  useNotificationListener("export-finished", onNotification);
  useNotificationListener("import-finished", onNotification);

  return null;
}
