import { useCallback, useEffect, useMemo, useState, useSyncExternalStore } from "react";
import { useQuery, useQueryClient, type QueryClient } from "@tanstack/react-query";
import { useProjectStore } from "@seliseblocks/genesis-os";
import { localizationQueryKeys } from "@/modules/localization/constants/query-keys";
import { languageManagerService } from "@/modules/localization/services/language-manager.service";
import type {
  IGetLocalizationTimelineResponse,
  ILocalizationTimelineEntry,
} from "@/modules/localization/models/language";
import {
  derivePublishStatus,
  PUBLISH_FAILED_LOG_FROM,
  PUBLISH_LOG_FROM_VALUES,
  PUBLISHED_LOG_FROM,
  type PublishStatus,
} from "@/modules/localization/utils/publish-status";

/** Refetch of each status query while Translations is open and the tab is visible. */
export const PUBLISH_STATUS_REFETCH_MS = 60_000;
export const PUBLISH_STATUS_STALE_MS = 30_000;
/** After "Publish": one poll of the latest-publish query every 5 s, for at most 24 polls (2 min). */
export const PUBLISH_POLL_MS = 5_000;
export const PUBLISH_MAX_POLLS = 24;
export const PUBLISH_POLL_WINDOW_MS = PUBLISH_POLL_MS * PUBLISH_MAX_POLLS;
export const CHANGES_SINCE_PAGE_SIZE = 20;

// ---------------------------------------------------------------------------------------------
// Browser-side marker for module and language changes, which the timeline does not record.
// It holds only the time of the earliest unpublished change, per tenant.
// ---------------------------------------------------------------------------------------------

const MARKER_PREFIX = "localization.unpublishedStructureChange.";
const markerListeners = new Set<() => void>();

const markerKey = (tenantId: string) => `${MARKER_PREFIX}${tenantId}`;

const notifyMarkerListeners = () => {
  markerListeners.forEach((listener) => listener());
};

export const readStructureChangeMarker = (tenantId: string): string | null => {
  if (!tenantId) return null;
  try {
    return globalThis.localStorage?.getItem(markerKey(tenantId)) ?? null;
  } catch {
    return null;
  }
};

/** Records a module or language change; keeps the earliest one until the next publish. */
export const recordStructureChange = (tenantId: string, at: Date = new Date()) => {
  if (!tenantId) return;
  try {
    const storage = globalThis.localStorage;
    if (!storage || storage.getItem(markerKey(tenantId))) return;
    storage.setItem(markerKey(tenantId), at.toISOString());
  } catch {
    return;
  }
  notifyMarkerListeners();
};

export const clearStructureChangeMarker = (tenantId: string) => {
  if (!tenantId) return;
  try {
    globalThis.localStorage?.removeItem(markerKey(tenantId));
  } catch {
    return;
  }
  notifyMarkerListeners();
};

const subscribeToMarker = (listener: () => void) => {
  markerListeners.add(listener);
  const onStorage = (event: StorageEvent) => {
    if (!event.key || event.key.startsWith(MARKER_PREFIX)) listener();
  };
  globalThis.addEventListener?.("storage", onStorage);
  return () => {
    markerListeners.delete(listener);
    globalThis.removeEventListener?.("storage", onStorage);
  };
};

/** Refetches the "changes since the last publish" query once, if Translations shows it. */
export const refreshPublishStatus = (queryClient: QueryClient) =>
  queryClient.invalidateQueries({
    queryKey: localizationQueryKeys.publishStatus.changesSincePrefix,
  });

// ---------------------------------------------------------------------------------------------

interface PublishRun {
  tenantId: string;
  startedAt: number;
  /** The latest publish operation at the click: null = none, undefined = it wasn't loaded. */
  baselineOperationId: string | null | undefined;
  /** Set when the poll window ended without a new publish operation. */
  timedOutAt?: number;
}

const firstOperation = (response: IGetLocalizationTimelineResponse | undefined) =>
  response?.operations?.[0] ?? null;

const isNewerThanRun = (entry: ILocalizationTimelineEntry | null, run: PublishRun) => {
  if (!entry) return false;
  if (run.baselineOperationId !== undefined) return entry.operationId !== run.baselineOperationId;
  return Date.parse(entry.createDate) > run.startedAt;
};

const statusQueryOptions = {
  retry: 1,
  staleTime: PUBLISH_STATUS_STALE_MS,
  refetchOnWindowFocus: false,
  // No refetch while the tab is hidden.
  refetchIntervalInBackground: false,
} as const;

export interface UsePublishStatusResult {
  status: PublishStatus;
  /** The last publish started here ended its poll window without a result. */
  isSlow: boolean;
  /** Call after `POST /Key/GenerateUilmFile` succeeded. */
  onPublishStarted: () => void;
  /** Refetches the changes since the last publish (after an async translate or import ends). */
  refresh: () => void;
}

/**
 * The "Publish Changes" status for the selected project, derived from the localization timeline
 * and this browser's record of module and language changes. Used only on the Translations page.
 */
export const usePublishStatus = (): UsePublishStatusResult => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  const queryClient = useQueryClient();
  const [run, setRun] = useState<PublishRun | null>(null);
  const activeRun = run?.tenantId === tenantId ? run : null;
  const isInPollWindow = !!activeRun && activeRun.timedOutAt === undefined;

  const latestQuery = useQuery({
    ...statusQueryOptions,
    queryKey: localizationQueryKeys.publishStatus.latest(tenantId),
    queryFn: () =>
      languageManagerService.getLocalizationTimeline({
        pageNumber: 1,
        pageSize: 1,
        logFromValues: PUBLISH_LOG_FROM_VALUES,
      }),
    enabled: !!tenantId,
    refetchInterval: (query) =>
      isInPollWindow && !isNewerThanRun(firstOperation(query.state.data), activeRun)
        ? PUBLISH_POLL_MS
        : PUBLISH_STATUS_REFETCH_MS,
  });
  const latest = latestQuery.isSuccess ? firstOperation(latestQuery.data) : null;
  const needsLastPublished = latest?.logFrom === PUBLISH_FAILED_LOG_FROM;

  const lastPublishedQuery = useQuery({
    ...statusQueryOptions,
    queryKey: localizationQueryKeys.publishStatus.lastPublished(tenantId),
    queryFn: () =>
      languageManagerService.getLocalizationTimeline({
        pageNumber: 1,
        pageSize: 1,
        logFromValues: [PUBLISHED_LOG_FROM],
      }),
    enabled: !!tenantId && needsLastPublished,
    refetchInterval: PUBLISH_STATUS_REFETCH_MS,
  });

  let lastPublished: ILocalizationTimelineEntry | null = null;
  if (latest?.logFrom === PUBLISHED_LOG_FROM) lastPublished = latest;
  else if (needsLastPublished) lastPublished = firstOperation(lastPublishedQuery.data);

  const isStartDateReady =
    latestQuery.isSuccess && (!needsLastPublished || lastPublishedQuery.isSuccess);
  const startDate = lastPublished?.createDate ?? "";

  const changesSinceQuery = useQuery({
    ...statusQueryOptions,
    queryKey: localizationQueryKeys.publishStatus.changesSince(tenantId, startDate),
    queryFn: () =>
      languageManagerService.getLocalizationTimeline({
        pageNumber: 1,
        pageSize: CHANGES_SINCE_PAGE_SIZE,
        excludeLogFromValues: PUBLISH_LOG_FROM_VALUES,
        createDateRange: startDate ? { startDate } : undefined,
      }),
    enabled: !!tenantId && isStartDateReady,
    refetchInterval: PUBLISH_STATUS_REFETCH_MS,
    // A new publish moves the start date; keep this project's previous answer meanwhile.
    placeholderData: (previous, previousQuery) =>
      previousQuery?.queryKey[2] === tenantId ? previous : undefined,
  });

  const structureChangeAt = useSyncExternalStore(
    subscribeToMarker,
    () => readStructureChangeMarker(tenantId),
    () => null,
  );

  // A failed refetch keeps the last data, so a finished publish stays finished.
  const isRunFinished = !!activeRun && isNewerThanRun(firstOperation(latestQuery.data), activeRun);
  const isPublishing = isInPollWindow && !isRunFinished;
  const isSlow =
    activeRun?.timedOutAt !== undefined &&
    !isRunFinished &&
    // The "taking longer" note stays until the next refetch of the latest publish.
    latestQuery.dataUpdatedAt <= activeRun.timedOutAt;

  // A publish started here finished: drop the browser marker it covered.
  useEffect(() => {
    if (!activeRun || !isRunFinished || latest?.logFrom !== PUBLISHED_LOG_FROM) return;
    const marker = readStructureChangeMarker(activeRun.tenantId);
    if (marker && Date.parse(marker) <= activeRun.startedAt) {
      clearStructureChangeMarker(activeRun.tenantId);
    }
  }, [activeRun, isRunFinished, latest]);

  // The poll window ends after 24 polls (2 min) without a new publish operation.
  useEffect(() => {
    if (!activeRun || activeRun.timedOutAt !== undefined || isRunFinished) return;
    const remaining = Math.max(0, activeRun.startedAt + PUBLISH_POLL_WINDOW_MS - Date.now());
    const timer = setTimeout(() => {
      setRun((current) =>
        current === activeRun ? { ...current, timedOutAt: Date.now() } : current,
      );
    }, remaining);
    return () => clearTimeout(timer);
  }, [activeRun, isRunFinished]);

  // A publish newer than the marker covers it.
  useEffect(() => {
    if (!structureChangeAt || !lastPublished) return;
    if (Date.parse(lastPublished.createDate) > Date.parse(structureChangeAt)) {
      clearStructureChangeMarker(tenantId);
    }
  }, [structureChangeAt, lastPublished, tenantId]);

  const onPublishStarted = useCallback(() => {
    if (!tenantId) return;
    const cached = queryClient.getQueryState<IGetLocalizationTimelineResponse>(
      localizationQueryKeys.publishStatus.latest(tenantId),
    );
    setRun({
      tenantId,
      startedAt: Date.now(),
      baselineOperationId:
        cached?.status === "success"
          ? (firstOperation(cached.data)?.operationId ?? null)
          : undefined,
    });
  }, [queryClient, tenantId]);

  const isUnavailable =
    latestQuery.isError ||
    !latestQuery.isSuccess ||
    (needsLastPublished && !lastPublishedQuery.isSuccess) ||
    changesSinceQuery.isError ||
    !changesSinceQuery.data;

  const status = useMemo(
    () =>
      derivePublishStatus({
        isPublishing,
        isUnavailable,
        latest,
        lastPublished,
        changesSince: changesSinceQuery.data ?? null,
        structureChangeAt,
      }),
    [isPublishing, isUnavailable, latest, lastPublished, changesSinceQuery.data, structureChangeAt],
  );

  const refresh = useCallback(() => {
    void refreshPublishStatus(queryClient);
  }, [queryClient]);

  return {
    status,
    isSlow,
    onPublishStarted,
    refresh,
  };
};
