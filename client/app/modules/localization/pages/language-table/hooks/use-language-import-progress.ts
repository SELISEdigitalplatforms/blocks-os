import { useCallback, useEffect, useEffectEvent, useRef, useState } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { useNotificationListener } from "@/modules/localization/notification";
import { localizationQueryKeys } from "@/modules/localization/constants/query-keys";
import type {
  ILanguageImportRequest,
  ILanguageImportResult,
} from "@/modules/localization/models/language";
import { toast } from "@/hooks/use-toast";
import { tStatic } from "@seliseblocks/genesis-os/i18n";

const LOCALIZATION_LANGUAGE_TABLE_MODULE = "localization.language-table";

export type LanguageImportStatus = "processing" | "finalizing" | "delayed" | "failed";

export interface LanguageImportProgress {
  status: LanguageImportStatus;
  pendingCorrelationIds: string[];
  fileNames: string[];
  baselineTotalCount: number;
}

interface LanguageKeysQueryResult {
  data?: { totalCount?: number | null; keys?: { moduleId?: string }[] };
}

interface LanguageModuleItem {
  itemId?: string;
}

/** Count probes while processing: the first after 15 s, then every 5 s, at most 60 (A3). */
export const IMPORT_PROBE_INITIAL_DELAY_MS = 15_000;
export const IMPORT_PROBE_INTERVAL_MS = 5_000;
export const IMPORT_PROBE_MAX_ATTEMPTS = 60;

// Backs off 2s, 4s, 8s, then every 15s: about 2.5 minutes before giving up.
const MODULE_SYNC_MAX_ATTEMPTS = 12;
const MODULE_SYNC_BASE_DELAY_MS = 2000;
const MODULE_SYNC_MAX_DELAY_MS = 15000;

export const getModuleSyncDelay = (attempt: number) =>
  Math.min(MODULE_SYNC_BASE_DELAY_MS * 2 ** attempt, MODULE_SYNC_MAX_DELAY_MS);

interface UseLanguageImportProgressOptions {
  totalCount: number;
  /** One request for the active view: the paged list's page, or the All view's first chunk. */
  refetch?: () => Promise<LanguageKeysQueryResult>;
  /** The active filter's total from a single-row request; never refetches a list. */
  probeTotalCount?: () => Promise<number>;
}

const parseObject = (value: unknown): Record<string, unknown> | null => {
  if (!value) return null;
  if (typeof value === "object") return value as Record<string, unknown>;
  if (typeof value !== "string") return null;

  try {
    const parsed = JSON.parse(value);
    return parsed && typeof parsed === "object" ? (parsed as Record<string, unknown>) : null;
  } catch {
    return null;
  }
};

const getString = (source: Record<string, unknown> | null | undefined, keys: string[]) => {
  for (const key of keys) {
    const value = source?.[key];
    if (typeof value === "string" && value.trim()) return value;
  }
  return undefined;
};

const getBoolean = (source: Record<string, unknown> | null | undefined, keys: string[]) => {
  for (const key of keys) {
    const value = source?.[key];
    if (typeof value === "boolean") return value;
    if (typeof value === "string" && ["true", "false"].includes(value.toLowerCase())) {
      return value.toLowerCase() === "true";
    }
  }
  return undefined;
};

const getNumber = (source: Record<string, unknown> | null | undefined, keys: string[]) => {
  for (const key of keys) {
    const value = source?.[key];
    if (typeof value === "number" && Number.isFinite(value)) return value;
  }
  return 0;
};

/** The import notification's `Result` (SPEC20 §6.7), in either casing, or null when it has none. */
const readImportResult = (value: unknown): ILanguageImportResult | null => {
  const result = parseObject(value);
  if (!result) return null;
  const languages = result.skippedLanguages ?? result.SkippedLanguages;
  return {
    created: getNumber(result, ["created", "Created"]),
    updated: getNumber(result, ["updated", "Updated"]),
    unchanged: getNumber(result, ["unchanged", "Unchanged"]),
    skipped: getNumber(result, ["skipped", "Skipped"]),
    newModules: getNumber(result, ["newModules", "NewModules"]),
    skippedLanguages: Array.isArray(languages)
      ? languages.filter((language): language is string => typeof language === "string")
      : [],
    errorCode: getString(result, ["errorCode", "ErrorCode"]) ?? null,
  };
};

export interface LanguageImportNotification {
  correlationId?: string;
  isSuccess?: boolean;
  fileId?: string;
  result: ILanguageImportResult | null;
}

/**
 * Reads a `language-import-export` notification: the correlation id (`ResponseKey`), the outcome and
 * the import's result counts. The envelope arrives as objects or JSON strings, in either casing.
 */
export const parseLanguageImportNotification = (
  notificationData: unknown,
): LanguageImportNotification => {
  const root = parseObject(notificationData);
  const message = parseObject(root?.message ?? root?.Message);
  const notification = message ?? root;
  const payload = parseObject(notification?.payload ?? notification?.Payload);
  const denormalizedPayload = parseObject(
    notification?.denormalizedPayload ??
      notification?.DenormalizedPayload ??
      root?.denormalizedPayload ??
      root?.DenormalizedPayload,
  );
  const denormalizedMessage = parseObject(
    denormalizedPayload?.message ?? denormalizedPayload?.Message,
  );

  return {
    correlationId:
      getString(payload, ["responseKey", "ResponseKey", "correlationId", "CorrelationId"]) ??
      getString(notification, ["responseKey", "ResponseKey", "correlationId", "CorrelationId"]),
    isSuccess:
      getBoolean(denormalizedPayload, ["isSuccess", "IsSuccess"]) ??
      getBoolean(denormalizedMessage, ["isSuccess", "IsSuccess"]) ??
      getBoolean(notification, ["isSuccess", "IsSuccess"]),
    fileId:
      getString(denormalizedMessage, ["FileId", "fileId"]) ??
      getString(denormalizedPayload, ["FileId", "fileId"]),
    result: readImportResult(
      denormalizedMessage?.Result ??
        denormalizedMessage?.result ??
        denormalizedPayload?.Result ??
        denormalizedPayload?.result,
    ),
  };
};

export const getImportFileLabel = (fileNames: string[]) => {
  if (fileNames.length === 0)
    return tStatic(LOCALIZATION_LANGUAGE_TABLE_MODULE, "USE_LANGUAGE_IMPORT_PROGRESS.FILE_FALLBACK");
  if (fileNames.length === 1) return fileNames[0];
  return tStatic(LOCALIZATION_LANGUAGE_TABLE_MODULE, "USE_LANGUAGE_IMPORT_PROGRESS.FILE_AND_MORE", {
    name: fileNames[0],
    count: fileNames.length - 1,
  });
};

export const useLanguageImportProgress = ({
  totalCount,
  refetch,
  probeTotalCount,
}: Readonly<UseLanguageImportProgressOptions>) => {
  const queryClient = useQueryClient();
  const [progress, setProgress] = useState<LanguageImportProgress | null>(null);
  const [isSyncingModules, setIsSyncingModules] = useState(false);
  const progressRef = useRef<LanguageImportProgress | null>(null);
  const isMountedRef = useRef(true);

  useEffect(() => {
    isMountedRef.current = true;
    return () => {
      isMountedRef.current = false;
    };
  }, []);

  const syncModulesForKeys = useCallback(
    async (keys: { moduleId?: string }[] | undefined) => {
      const moduleIds = new Set(
        (keys ?? []).map((key) => key.moduleId).filter((id): id is string => !!id),
      );
      if (moduleIds.size === 0) return;

      const hasMissingModules = () => {
        const knownIds = new Set(
          queryClient
            .getQueriesData<LanguageModuleItem[]>({ queryKey: localizationQueryKeys.modules.all })
            .flatMap(([, data]) => (Array.isArray(data) ? data : []))
            .map((module) => module.itemId),
        );
        return [...moduleIds].some((id) => !knownIds.has(id));
      };

      if (!hasMissingModules()) return;

      setIsSyncingModules(true);
      try {
        for (let attempt = 0; attempt < MODULE_SYNC_MAX_ATTEMPTS; attempt += 1) {
          await new Promise((resolve) => setTimeout(resolve, getModuleSyncDelay(attempt)));
          if (!isMountedRef.current) return;
          try {
            await queryClient.refetchQueries({
              queryKey: localizationQueryKeys.modules.all,
              type: "active",
            });
          } catch {
            // Keep retrying through transient module-query failures.
          }
          if (!isMountedRef.current || !hasMissingModules()) return;
        }
      } finally {
        if (isMountedRef.current) setIsSyncingModules(false);
      }
    },
    [queryClient],
  );

  const onImportStarted = useCallback(
    ({ correlationId, fileName }: ILanguageImportRequest) => {
      setProgress((current) => {
        const joinsCurrentBatch = current?.status === "processing";
        const next: LanguageImportProgress = joinsCurrentBatch
          ? {
              ...current,
              pendingCorrelationIds: current.pendingCorrelationIds.includes(correlationId)
                ? current.pendingCorrelationIds
                : [...current.pendingCorrelationIds, correlationId],
              fileNames: current.fileNames.includes(fileName)
                ? current.fileNames
                : [...current.fileNames, fileName],
            }
          : {
              status: "processing",
              pendingCorrelationIds: [correlationId],
              fileNames: [fileName],
              baselineTotalCount: totalCount,
            };
        progressRef.current = next;
        return next;
      });
    },
    [totalCount],
  );

  const onImportRequestFailed = useCallback((correlationId: string) => {
    setProgress((current) => {
      if (!current) return null;
      const pendingCorrelationIds = current.pendingCorrelationIds.filter(
        (id) => id !== correlationId,
      );
      const next = pendingCorrelationIds.length > 0 ? { ...current, pendingCorrelationIds } : null;
      progressRef.current = next;
      return next;
    });
  }, []);

  const probeCount = useEffectEvent(async () => probeTotalCount?.());

  const moveOn = useEffectEvent((status: "finalizing" | "delayed") => {
    setProgress((current) => {
      if (current?.status !== "processing") return current;
      const next = { ...current, status };
      progressRef.current = next;
      return next;
    });
  });

  // The import is done: one list request for the active view, then the toast. No count comparison,
  // so a re-import of existing keys completes too (H10).
  const completeImport = useEffectEvent(async () => {
    if (!progressRef.current) return;
    // Every key list goes stale without a fetch; only the active view is refetched below.
    await queryClient.invalidateQueries({
      queryKey: localizationQueryKeys.languageKeys.all,
      refetchType: "none",
    });
    let result: LanguageKeysQueryResult | undefined;
    try {
      result = await refetch?.();
    } catch {
      // The toast still reports the import; the list shows its own error state.
    }
    await Promise.allSettled([
      queryClient.invalidateQueries({ queryKey: localizationQueryKeys.modules.all }),
      queryClient.invalidateQueries({ queryKey: localizationQueryKeys.languages.all }),
      // An import can add duplicates, or turn on duplicate prevention on the worker side.
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.languageKeys.duplicateSummaryPrefix,
      }),
    ]);
    // A new import (processing) or a failure took over meanwhile.
    if (!isMountedRef.current || progressRef.current?.status !== "finalizing") return;
    progressRef.current = null;
    setProgress(null);
    toast({
      variant: "success",
      title: tStatic(
        LOCALIZATION_LANGUAGE_TABLE_MODULE,
        "USE_LANGUAGE_IMPORT_PROGRESS.IMPORT_COMPLETE_TITLE",
      ),
      description: tStatic(
        LOCALIZATION_LANGUAGE_TABLE_MODULE,
        "USE_LANGUAGE_IMPORT_PROGRESS.IMPORT_COMPLETE_DESCRIPTION",
      ),
    });
    void syncModulesForKeys(result?.data?.keys);
  });

  const handleNotification = useCallback((notificationData: unknown) => {
    const current = progressRef.current;
    if (!current || current.pendingCorrelationIds.length === 0) {
      return;
    }

    const { correlationId, isSuccess } = parseLanguageImportNotification(notificationData);

    const findMatchingCorrelationId = () => {
      if (correlationId) {
        return current.pendingCorrelationIds.find((id) => id === correlationId);
      }
      if (current.pendingCorrelationIds.length === 1) {
        return current.pendingCorrelationIds[0];
      }
      return undefined;
    };

    const matchingId = findMatchingCorrelationId();
    if (!matchingId) {
      return;
    }

    const pendingCorrelationIds = current.pendingCorrelationIds.filter((id) => id !== matchingId);
    const nextStatus: LanguageImportProgress["status"] = (() => {
      if (isSuccess === false) return "failed";
      if (pendingCorrelationIds.length === 0) return "finalizing";
      return "processing";
    })();
    const next: LanguageImportProgress =
      isSuccess === false
        ? { ...current, status: "failed", pendingCorrelationIds: [] }
        : { ...current, status: nextStatus, pendingCorrelationIds };

    progressRef.current = next;
    setProgress(next);

    if (isSuccess === false) {
      toast({
        variant: "destructive",
        title: tStatic(
          LOCALIZATION_LANGUAGE_TABLE_MODULE,
          "USE_LANGUAGE_IMPORT_PROGRESS.IMPORT_FAILED_TITLE",
        ),
        description: tStatic(
          LOCALIZATION_LANGUAGE_TABLE_MODULE,
          "USE_LANGUAGE_IMPORT_PROGRESS.IMPORT_FAILED_DESCRIPTION",
        ),
      });
    }
  }, []);

  useNotificationListener("language-import-export", handleNotification);

  // `finalizing` (set by the last success notification, or by a probe that saw the count grow)
  // completes the import; `processing` probes the count; `delayed` and `failed` send nothing and
  // wait for a notification (A3, C14).
  useEffect(() => {
    const status = progress?.status;
    if (status === "finalizing") {
      void completeImport();
      return;
    }
    if (status !== "processing") return;

    const baselineTotalCount = progress?.baselineTotalCount ?? 0;
    let cancelled = false;
    let timeoutId: ReturnType<typeof setTimeout> | undefined;
    let attempts = 0;

    const probe = async () => {
      attempts += 1;
      try {
        const total = await probeCount();
        if (cancelled) return;
        if (total !== undefined && total > baselineTotalCount) {
          moveOn("finalizing");
          return;
        }
      } catch {
        // A failed probe counts as an attempt.
      }
      if (cancelled) return;

      if (attempts >= IMPORT_PROBE_MAX_ATTEMPTS) {
        moveOn("delayed");
        return;
      }
      timeoutId = setTimeout(probe, IMPORT_PROBE_INTERVAL_MS);
    };

    timeoutId = setTimeout(probe, IMPORT_PROBE_INITIAL_DELAY_MS);
    return () => {
      cancelled = true;
      if (timeoutId) clearTimeout(timeoutId);
    };
  }, [progress?.status, progress?.baselineTotalCount]);

  return { progress, isSyncingModules, onImportStarted, onImportRequestFailed };
};
