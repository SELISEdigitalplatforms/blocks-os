import { useCallback, useEffect, useRef } from "react";
import { useNavigate } from "react-router";
import { useQueryClient } from "@tanstack/react-query";
import { useProjectStore, useScopedPath } from "@seliseblocks/genesis-os";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { toast } from "@/hooks/use-toast";
import { ToastAction } from "@/components/ui-kits/toaster/toast";
import { localizationQueryKeys } from "@/modules/localization/constants/query-keys";
import { useNotificationListener } from "@/modules/localization/notification";
import { languageManagerService } from "@/modules/localization/services/language-manager.service";
import type { ExportStatus } from "@/modules/localization/models/language";
import { downloadExportFile } from "./download-export";
import { errorStatus, jobErrorText } from "./export-error-text";
import { useExportTrackerStore, type ITrackedExport } from "./use-export-tracker-store";

const MODULE = "localization.tools";

/** How often tracked exports are checked with GetUilmExport, and the youngest export that is checked. */
export const RECONCILE_INTERVAL_MS = 15_000;
/** A Ready export downloads by itself only this long after it was started (D3); later it gets a Download action. */
export const AUTO_DOWNLOAD_WINDOW_MS = 10 * 60_000;
/** An export still running this long after it was started is checked once more, then no longer tracked. */
export const STALE_AFTER_MS = 60 * 60_000;

const NO_EXPORTS: ITrackedExport[] = [];

/** Results already handled in this tab (per project and file), so a duplicate never downloads or toasts twice (C8). */
const handled = new Set<string>();
/** When each export was last checked, so a remount does not check it again within the interval (C11). */
const lastChecked = new Map<string, number>();

/** Test hook: forgets what this tab has handled and checked. */
export const resetExportTrackerMemory = () => {
  handled.clear();
  lastChecked.clear();
};

export interface IExportResult {
  status: Exclude<ExportStatus, "InProgress">;
  fileName?: string;
  keyCount?: number | null;
  errorCode?: string | null;
  errorMessage?: string | null;
}

type UnknownRecord = Record<string, unknown>;

const parseObject = (value: unknown): UnknownRecord | null => {
  if (!value) return null;
  if (typeof value === "object") return value as UnknownRecord;
  if (typeof value !== "string") return null;
  try {
    const parsed = JSON.parse(value);
    return parsed && typeof parsed === "object" ? (parsed as UnknownRecord) : null;
  } catch {
    return null;
  }
};

const firstString = (sources: (UnknownRecord | null)[], keys: string[]) => {
  for (const source of sources) {
    for (const key of keys) {
      const value = source?.[key];
      if (typeof value === "string" && value.trim()) return value;
    }
  }
  return undefined;
};

const firstBoolean = (source: UnknownRecord | null, keys: string[]) => {
  for (const key of keys) {
    const value = source?.[key];
    if (typeof value === "boolean") return value;
    if (typeof value === "string" && ["true", "false"].includes(value.toLowerCase())) {
      return value.toLowerCase() === "true";
    }
  }
  return undefined;
};

/**
 * Reads an export result from a `language-import-export` event: the correlation from `responseKey`, and the
 * outcome from `denormalizedPayload.Message` (SPEC23 §6.8). Accepts the shapes genesis-os has delivered (flat,
 * or wrapped in `message`, with `responseKey` at the top or under `payload`).
 */
export const extractExportResult = (detail: unknown) => {
  const root = parseObject(detail);
  const notification = parseObject(root?.message ?? root?.Message) ?? root;
  const payload = parseObject(notification?.payload ?? notification?.Payload);
  const denormalized = parseObject(
    notification?.denormalizedPayload ??
      notification?.DenormalizedPayload ??
      root?.denormalizedPayload ??
      root?.DenormalizedPayload,
  );
  const message = parseObject(denormalized?.Message ?? denormalized?.message) ?? denormalized;
  const keyCount = message?.KeyCount ?? message?.keyCount;

  return {
    correlationId: firstString([root, notification, payload], ["responseKey", "ResponseKey"]),
    fileId: firstString([message, denormalized], ["FileId", "fileId"]),
    isSuccess: firstBoolean(message, ["IsSuccess", "isSuccess"]),
    fileName: firstString([message], ["FileName", "fileName"]),
    errorCode: firstString([message], ["ErrorCode", "errorCode"]),
    errorMessage: firstString([message], ["ErrorMessage", "errorMessage"]),
    keyCount: typeof keyCount === "number" ? keyCount : undefined,
  };
};

/**
 * Follows every export started in this tab until it finishes, on any Localization page (mounted once by
 * LocalizationPageLayout). A result comes from the notification or, when that was missed, from GetUilmExport:
 * Ready downloads the file (within 10 minutes of the start) or offers it, Failed shows the server's reason.
 * Renders nothing.
 */
export function ExportTracker() {
  const { t } = useT(MODULE);
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  const entries = useExportTrackerStore((state) => state.byTenant[tenantId]) ?? NO_EXPORTS;
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const scoped = useScopedPath();
  const reconcilingRef = useRef(false);

  const openHistory = useCallback(
    () => navigate(scoped("services/language/export-history")),
    [navigate, scoped],
  );

  const offerDownload = useCallback(
    (entry: ITrackedExport, title: string, description: string, failed: boolean) => {
      const retry = async () => {
        try {
          await downloadExportFile(entry.fileId, tenantId, entry.fileName);
        } catch {
          toast({
            title: t("EXPORT_TRACKER.DOWNLOAD_FAILED"),
            description: entry.fileName,
            variant: "destructive",
          });
        }
      };
      toast({
        title,
        description,
        variant: failed ? "destructive" : "success",
        action: (
          <ToastAction altText={t("EXPORT_TRACKER.DOWNLOAD")} onClick={() => void retry()}>
            {t("EXPORT_TRACKER.DOWNLOAD")}
          </ToastAction>
        ),
      });
    },
    [t, tenantId],
  );

  const finish = useCallback(
    async (entry: ITrackedExport, result: IExportResult) => {
      const key = `${tenantId}\u0000${entry.fileId}`;
      if (handled.has(key)) return;
      handled.add(key);
      useExportTrackerStore.getState().remove(tenantId, entry.fileId);
      const fileName = result.fileName || entry.fileName;
      const tracked = { ...entry, fileName };

      if (result.status === "Ready") {
        if (Date.now() - entry.startedAt <= AUTO_DOWNLOAD_WINDOW_MS) {
          try {
            await downloadExportFile(entry.fileId, tenantId, fileName);
            const description =
              typeof result.keyCount === "number"
                ? t("EXPORT_TRACKER.DOWNLOADED_DESCRIPTION", { fileName, count: result.keyCount })
                : fileName;
            toast({
              title: t("EXPORT_TRACKER.DOWNLOADED_TITLE"),
              description,
              variant: "success",
              action: (
                <ToastAction
                  altText={t("EXPORT_TRACKER.DOWNLOAD_AGAIN")}
                  onClick={() =>
                    void downloadExportFile(entry.fileId, tenantId, fileName).catch(() =>
                      toast({
                        title: t("EXPORT_TRACKER.DOWNLOAD_FAILED"),
                        description: fileName,
                        variant: "destructive",
                      }),
                    )
                  }
                >
                  {t("EXPORT_TRACKER.DOWNLOAD_AGAIN")}
                </ToastAction>
              ),
            });
          } catch {
            offerDownload(tracked, t("EXPORT_TRACKER.DOWNLOAD_FAILED"), fileName, true);
          }
        } else {
          offerDownload(tracked, t("EXPORT_TRACKER.READY_TITLE"), fileName, false);
        }
      } else {
        toast({
          title: t("EXPORT_TRACKER.FAILED_TITLE"),
          description: jobErrorText(result.errorCode, result.errorMessage),
          variant: "destructive",
          action: (
            <ToastAction altText={t("EXPORT_TRACKER.EXPORT_HISTORY")} onClick={openHistory}>
              {t("EXPORT_TRACKER.EXPORT_HISTORY")}
            </ToastAction>
          ),
        });
      }

      void queryClient.invalidateQueries({ queryKey: localizationQueryKeys.exportHistory.all });
    },
    [offerDownload, openHistory, queryClient, t, tenantId],
  );

  const onNotification = useCallback(
    (detail: unknown) => {
      if (!tenantId) return;
      const result = extractExportResult(detail);
      if (result.isSuccess === undefined) return;
      const entry = useExportTrackerStore
        .getState()
        .listFor(tenantId)
        .find(
          (e) =>
            (result.fileId !== undefined && e.fileId === result.fileId) ||
            (result.correlationId !== undefined && e.correlationId === result.correlationId),
        );
      // Imports, other tabs' exports and old messages match nothing and are ignored (C7).
      if (!entry) return;
      void finish(entry, {
        status: result.isSuccess ? "Ready" : "Failed",
        fileName: result.fileName,
        keyCount: result.keyCount,
        errorCode: result.errorCode,
        errorMessage: result.errorMessage,
      });
    },
    [finish, tenantId],
  );

  useNotificationListener("language-import-export", onNotification);

  const reconcile = useCallback(async () => {
    if (!tenantId || reconcilingRef.current) return;
    if (typeof document !== "undefined" && document.visibilityState !== "visible") return;
    reconcilingRef.current = true;
    try {
      const now = Date.now();
      const due = useExportTrackerStore
        .getState()
        .listFor(tenantId)
        .filter(
          (e) =>
            now - e.startedAt >= RECONCILE_INTERVAL_MS &&
            now - (lastChecked.get(e.fileId) ?? 0) >= RECONCILE_INTERVAL_MS,
        );
      const check = async (entry: ITrackedExport) => {
        lastChecked.set(entry.fileId, Date.now());
        try {
          const record = await languageManagerService.getUilmExport(entry.fileId);
          if (record.status === "Ready" || record.status === "Failed") {
            await finish(entry, {
              status: record.status,
              fileName: record.fileName,
              keyCount: record.keyCount,
              errorCode: record.errorCode,
              errorMessage: record.errorMessage,
            });
          } else if (record.status === undefined) {
            // A record without a status is an old, finished (Ready) one.
            await finish(entry, { status: "Ready", fileName: record.fileName });
          } else if (Date.now() - entry.startedAt > STALE_AFTER_MS) {
            useExportTrackerStore.getState().remove(tenantId, entry.fileId);
          }
        } catch (error) {
          // 404: the project has no such export any more; drop it quietly. Anything else: try again next tick (C10).
          if (errorStatus(error) === 404) {
            useExportTrackerStore.getState().remove(tenantId, entry.fileId);
          }
        }
      };
      // One export at a time, in order, as before: each check starts after the previous one has finished.
      await due.reduce<Promise<void>>(
        (previous, entry) => previous.then(() => check(entry)),
        Promise.resolve(),
      );
    } finally {
      reconcilingRef.current = false;
    }
  }, [finish, tenantId]);

  const hasEntries = entries.length > 0;
  useEffect(() => {
    if (!hasEntries) return undefined;
    void reconcile();
    const timer = setInterval(() => void reconcile(), RECONCILE_INTERVAL_MS);
    const onVisible = () => {
      if (document.visibilityState === "visible") void reconcile();
    };
    document.addEventListener("visibilitychange", onVisible);
    return () => {
      clearInterval(timer);
      document.removeEventListener("visibilitychange", onVisible);
    };
  }, [hasEntries, reconcile]);

  return null;
}

export default ExportTracker;
