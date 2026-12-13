import { useCallback, useEffect } from "react";
import { useImpersonateStore } from "@seliseblocks/genesis-os";
import { tStatic } from "@seliseblocks/genesis-os/i18n";
import { showErrorToast, toast } from "@/hooks/use-toast";
import { useNotificationListener } from "@/cross-modules/communication/hooks/use-notification-listener";
import {
  useSchemaDataExportStore,
  type PendingSchemaDataExport,
} from "@/components/schema-data-export/schema-data-export.store";
import { readSchemaDataExportNotification } from "@/components/schema-data-export/schema-data-export-notification";
import { currentTokenProject } from "@/components/schema-data-export/token-project";

/**
 * The toasts' texts live in the data module's `data.gateway.schema` namespace. An export starts only from the Data
 * tab, which registers that namespace first, so the keys resolve on any page afterwards.
 */
export const SCHEMA_DATA_EXPORT_MODULE = "data.gateway.schema";

const text = (key: string, options?: Record<string, string>) =>
  tStatic(SCHEMA_DATA_EXPORT_MODULE, key, options);

/** "Data export failed. Please try again." for a failed request or job (C3, C4, C5). */
export const showSchemaDataExportFailedToast = () =>
  showErrorToast({ errors: [text("SCHEMA_DATA_EXPORT.FAILED")] });

type StorageServiceModule = typeof import("@/modules/data/storage/services/storage.service");
let storageServiceLoad: Promise<StorageServiceModule> | null = null;

/** The data module's storage service, loaded once on first use so the main chunk stays free of it (C13). */
const loadStorageService = (): Promise<StorageServiceModule> => {
  storageServiceLoad ??= import("@/modules/data/storage/services/storage.service").catch(
    (error: unknown) => {
      // A failed chunk load is retried by the next download.
      storageServiceLoad = null;
      throw error;
    },
  );
  return storageServiceLoad;
};

/** Fetches the download URL and clicks it; false when there is no URL to download. */
const fetchAndDownload = async (fileId: string, projectKey: string): Promise<boolean> => {
  const { storageService } = await loadStorageService();
  const file = await storageService.file.getFilesDownloadUrl({ fileId, projectKey });
  if (!file?.isSuccess || !file.url) return false;
  clickDownload(file.url, file.name?.trim() ?? "");
  return true;
};

const clickDownload = (url: string, name: string) => {
  const anchor = document.createElement("a");
  anchor.href = url;
  anchor.download = name;
  document.body.appendChild(anchor);
  anchor.click();
  anchor.remove();
};

/**
 * Fetches the download URL in the export's project, downloads the file and removes the entry. Only the caller that
 * claims the entry proceeds, so a repeated notification or project change never downloads twice (C8). Only called
 * while the token's project is the export's project (C9).
 */
const downloadExport = async ({ fileId, projectKey }: PendingSchemaDataExport) => {
  const store = useSchemaDataExportStore.getState();
  if (!store.claimDownload(fileId)) return;
  const downloaded = await fetchAndDownload(fileId, projectKey).catch(() => false);
  store.remove(fileId);
  if (downloaded) {
    toast({
      title: text("common:STATUS"),
      description: text("SCHEMA_DATA_EXPORT.DOWNLOADED"),
      variant: "success",
    });
  } else {
    toast({
      title: text("SCHEMA_DATA_EXPORT.DOWNLOAD_FAILED"),
      description: text("SCHEMA_DATA_EXPORT.DOWNLOAD_FAILED_DESCRIPTION"),
      variant: "destructive",
    });
  }
};

/** Downloads every ready export of the token's current project (H7, C10). */
const downloadReadyExports = () => {
  const projectKey = currentTokenProject();
  if (!projectKey) return;
  for (const entry of Object.values(useSchemaDataExportStore.getState().pending)) {
    if (entry.ready && !entry.downloading && entry.projectKey === projectKey) {
      void downloadExport(entry);
    }
  }
};

/**
 * Downloads the schema data exports this browser tab started, wherever the user is in the console (D10, D12).
 * Mounted once in `main.tsx` next to `DataTransferProvider`; renders nothing. A finished export of the token's
 * project downloads at once; otherwise it waits, with one info toast, until the token's project is the export's
 * project again. Notifications for anything else are ignored.
 */
export function SchemaDataExportListener() {
  const onNotification = useCallback((detail: unknown) => {
    const notification = readSchemaDataExportNotification(detail);
    if (!notification) return;
    const store = useSchemaDataExportStore.getState();
    const entry = store.pending[notification.fileId];
    // Not started in this tab, already ready (toast shown) or being downloaded: nothing to do (C7, C8).
    if (!entry || entry.ready || entry.downloading) return;

    if (!notification.isSuccess) {
      store.remove(entry.fileId);
      showSchemaDataExportFailedToast();
      return;
    }
    if (currentTokenProject() === entry.projectKey) {
      void downloadExport(entry);
      return;
    }
    store.markReady(entry.fileId);
    toast({
      title: text("SCHEMA_DATA_EXPORT.READY_ELSEWHERE_TITLE"),
      description: text("SCHEMA_DATA_EXPORT.READY_ELSEWHERE_DESCRIPTION", {
        project: entry.projectName,
      }),
      variant: "info",
    });
  }, []);

  useNotificationListener("schema-export", onNotification);

  // A ready export downloads as soon as the token's project becomes its project.
  useEffect(() => {
    downloadReadyExports();
    return useImpersonateStore.subscribe(downloadReadyExports);
  }, []);

  return null;
}
