import { useProjectStore } from "@seliseblocks/genesis-os";
import { tStatic } from "@seliseblocks/genesis-os/i18n";
import {
  localizationQueryKeys,
  type LanguageKeyIssueCountFilters,
} from "../constants/query-keys";
import {
  ExportHistoryFilters,
  IBaseMutationResponse,
  IBlocksLanguageKey,
  IBlocksLanguageKeyResponse,
  IBulkKeyActionResponse,
  IDeleteKeysPayload,
  IDeleteModuleRequest,
  IGetGlossariesResponse,
  IGlossary,
  IGlossaryFilters,
  ILanguageConfig,
  IKeyListFilter,
  IModuleGets,
  IKeyUilmExport,
  ILanguageImportReviewKeysRequest,
} from "@/modules/localization/models/language";
import { languageManagerService } from "@/modules/localization/services/language-manager.service";
import type {
  GlossaryHistoryParams,
  IRestoreGlossaryVersionRequest,
} from "@/modules/localization/models/glossary-history";
import { getRuntimeEnv } from "@/lib/runtime-env";
import { useCallback, useEffect, useEffectEvent, useRef } from "react";
import {
  keepPreviousData,
  noop,
  useInfiniteQuery,
  useMutation,
  useQueries,
  useQuery,
  useQueryClient,
  type InfiniteData,
  type QueryClient,
} from "@tanstack/react-query";
import {
  allViewRefreshAfterSave,
  refreshKeysAfterGlossaryChange,
  refreshLanguageKeyLists,
  removeGlossaryFromLanguageKeyRows,
  removeLanguageKeyRows,
  replaceLanguageKeyRows,
  savedLanguageKeyRow,
} from "./language-key-list-cache";
import { recordStructureChange, refreshPublishStatus } from "./use-publish-status";

/** Paged lists stay fresh this long; mutations still invalidate them immediately. */
export const LANGUAGE_KEY_PAGE_STALE_TIME = 30_000;
/** Rows per chunk in the All view. */
export const LANGUAGE_KEY_CHUNK_SIZE = 100;
/** Chunks the All view keeps in memory (5,000 rows); older ones are evicted. */
export const MAX_LOADED_LANGUAGE_KEY_CHUNKS = 50;

export const useGetBlocksLanguageKey = (
  pageNumber: number,
  pageSize: number,
  searchKey: string,
  moduleIds: string[],
  isPartiallyTranslated: boolean,
  sortProperty = "",
  isDescending = false,
  createDateRange?: { startDate: string; endDate: string },
  lastUpdateDateRange?: { startDate: string; endDate: string },
  resourceSearchFilters?: { culture: string; searchText: string }[],
  missingLanguages?: string[],
  enabled = true,
  onlyDuplicates = false,
  hasGlossaryViolations = false,
) => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  const queryClient = useQueryClient();
  const pageQuery = (page: number) => ({
    queryKey: localizationQueryKeys.languageKeys.list(
      tenantId,
      page,
      pageSize,
      searchKey,
      moduleIds,
      isPartiallyTranslated,
      sortProperty,
      isDescending,
      createDateRange?.startDate ?? "",
      createDateRange?.endDate ?? "",
      lastUpdateDateRange?.startDate ?? "",
      lastUpdateDateRange?.endDate ?? "",
      resourceSearchFilters ?? [],
      missingLanguages ?? [],
      onlyDuplicates,
      hasGlossaryViolations,
    ),
    queryFn: ({ signal }: { signal: AbortSignal }) =>
      languageManagerService.fetchBlocksLanguageKey(
        {
          pageNumber: page,
          pageSize: pageSize,
          searchKey: searchKey,
          moduleIds: moduleIds,
          isPartiallyTranslated: isPartiallyTranslated,
          sortProperty: sortProperty,
          isDescending: isDescending,
          createDateRange: createDateRange,
          lastUpdateDateRange: lastUpdateDateRange,
          resourceSearchFilters: resourceSearchFilters,
          missingLanguages: missingLanguages,
          ...(onlyDuplicates ? { onlyDuplicates: true } : {}),
          ...(hasGlossaryViolations ? { hasGlossaryViolations: true } : {}),
        },
        { signal },
      ),
    staleTime: LANGUAGE_KEY_PAGE_STALE_TIME,
  });

  const query = useQuery({
    ...pageQuery(pageNumber),
    placeholderData: keepPreviousData,
    refetchOnMount: true,
    enabled,
  });

  // Prefetch the next page once this one has settled, so paging forward renders from cache.
  const isSettled = query.isSuccess && !query.isPlaceholderData && !query.isFetching;
  const hasNextPage = (pageNumber + 1) * pageSize < (query.data?.totalCount ?? 0);
  const nextPage = enabled && isSettled && hasNextPage ? pageQuery(pageNumber + 1) : null;
  const nextPageHash = nextPage ? JSON.stringify(nextPage.queryKey) : "";
  const prefetchNextPage = useEffectEvent(() => {
    // A failed prefetch is not surfaced; the page fetches again when the user opens it.
    if (nextPage) void queryClient.query(nextPage).catch(noop);
  });

  useEffect(() => {
    if (nextPageHash) prefetchNextPage();
  }, [nextPageHash]);

  return query;
};

/** Filters of the All view, plus whether it is the active view. */
export interface LanguageKeysInfiniteOptions {
  searchKey: string;
  moduleIds: string[];
  sortProperty: string;
  isDescending: boolean;
  createDateRange?: { startDate: string; endDate: string };
  lastUpdateDateRange?: { startDate: string; endDate: string };
  resourceSearchFilters?: { culture: string; searchText: string }[];
  missingLanguages?: string[];
  enabled?: boolean;
  onlyDuplicates?: boolean;
  /** Only keys with stored glossary violations ("Glossary issues"). */
  hasGlossaryViolations?: boolean;
}

/** The Key/Gets filter of the All view; its query and its "all matching" bulk actions both send it. */
export const buildKeyListFilter = ({
  searchKey,
  moduleIds,
  sortProperty,
  isDescending,
  createDateRange,
  lastUpdateDateRange,
  resourceSearchFilters,
  missingLanguages,
  onlyDuplicates = false,
  hasGlossaryViolations = false,
}: Omit<LanguageKeysInfiniteOptions, "enabled">): IKeyListFilter => ({
  searchKey,
  moduleIds,
  isPartiallyTranslated: false,
  sortProperty,
  isDescending,
  createDateRange,
  lastUpdateDateRange,
  resourceSearchFilters,
  missingLanguages,
  ...(onlyDuplicates ? { onlyDuplicates: true } : {}),
  ...(hasGlossaryViolations ? { hasGlossaryViolations: true } : {}),
});

/**
 * The All view: keys in chunks of {@link LANGUAGE_KEY_CHUNK_SIZE} through the keyset cursor, at most
 * {@link MAX_LOADED_LANGUAGE_KEY_CHUNKS} chunks in memory. Only the first chunk asks for the total;
 * later chunks carry it forward so it survives the first chunk being evicted.
 *
 * The duplicates filter's order is not a keyset, so the server refuses a cursor there; that list
 * (capped server-side) is chunked by page number instead, and the total decides when it ends.
 */
export const useGetBlocksLanguageKeysInfinite = ({
  searchKey,
  moduleIds,
  sortProperty,
  isDescending,
  createDateRange,
  lastUpdateDateRange,
  resourceSearchFilters,
  missingLanguages,
  enabled = true,
  onlyDuplicates = false,
  hasGlossaryViolations = false,
}: LanguageKeysInfiniteOptions) => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  const queryClient = useQueryClient();
  const queryKey = localizationQueryKeys.languageKeys.infinite(tenantId, {
    searchKey,
    moduleIds,
    sortProperty,
    isDescending,
    createStartDate: createDateRange?.startDate ?? "",
    createEndDate: createDateRange?.endDate ?? "",
    lastUpdateStartDate: lastUpdateDateRange?.startDate ?? "",
    lastUpdateEndDate: lastUpdateDateRange?.endDate ?? "",
    resourceSearchFilters: resourceSearchFilters ?? [],
    missingLanguages: missingLanguages ?? [],
    onlyDuplicates,
    hasGlossaryViolations,
  });

  // null is the first chunk; after it, a keyset cursor, or a page number under the duplicates filter.
  return useInfiniteQuery<
    IBlocksLanguageKeyResponse,
    Error,
    InfiniteData<IBlocksLanguageKeyResponse, string | number | null>,
    typeof queryKey,
    string | number | null
  >({
    queryKey,
    queryFn: async ({ pageParam, signal }) => {
      const page = await languageManagerService.fetchBlocksLanguageKey(
        {
          pageNumber: typeof pageParam === "number" ? pageParam : 0,
          pageSize: LANGUAGE_KEY_CHUNK_SIZE,
          ...buildKeyListFilter({
            searchKey,
            moduleIds,
            sortProperty,
            isDescending,
            createDateRange,
            lastUpdateDateRange,
            resourceSearchFilters,
            missingLanguages,
            onlyDuplicates,
            hasGlossaryViolations,
          }),
          cursor: typeof pageParam === "string" ? pageParam : undefined,
          includeTotalCount: pageParam === null,
        },
        { signal },
      );
      if (pageParam === null) return page;
      const loaded = queryClient.getQueryData<InfiniteData<IBlocksLanguageKeyResponse>>(queryKey);
      return { ...page, totalCount: loaded?.pages.at(-1)?.totalCount ?? null };
    },
    initialPageParam: null,
    getNextPageParam: (lastPage, _allPages, lastPageParam) => {
      if (onlyDuplicates) {
        const nextPage = (typeof lastPageParam === "number" ? lastPageParam : 0) + 1;
        return nextPage * LANGUAGE_KEY_CHUNK_SIZE < (lastPage.totalCount ?? 0)
          ? nextPage
          : undefined;
      }
      return lastPage.hasMore && lastPage.nextCursor ? lastPage.nextCursor : undefined;
    },
    maxPages: MAX_LOADED_LANGUAGE_KEY_CHUNKS,
    enabled,
    // Refetching would re-request every loaded chunk; mutations patch or reset this view instead,
    // and it is dropped when the table unmounts so a return visit starts from fresh first rows.
    staleTime: Infinity,
    gcTime: 0,
    refetchOnWindowFocus: false,
  });
};

export const useGetDuplicateSummary = () => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useQuery({
    queryKey: localizationQueryKeys.languageKeys.duplicateSummary(tenantId),
    queryFn: () => languageManagerService.fetchDuplicateSummary(),
    enabled: !!tenantId,
    // A failed summary only hides the chips; it is not worth retrying or surfacing.
    retry: false,
  });
};

/** Keys with stored glossary violations under the table's other filters; one row is fetched for the total. */
export const useGetGlossaryIssueCount = (filters: LanguageKeyIssueCountFilters) => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useQuery({
    queryKey: localizationQueryKeys.languageKeys.glossaryIssueCount(tenantId, filters),
    queryFn: ({ signal }) =>
      languageManagerService.fetchBlocksLanguageKey(
        {
          pageNumber: 0,
          pageSize: 1,
          searchKey: filters.searchKey,
          moduleIds: filters.moduleIds,
          isPartiallyTranslated: false,
          sortProperty: "KeyName",
          isDescending: false,
          createDateRange: optionalDateRange(filters.createStartDate, filters.createEndDate),
          lastUpdateDateRange: optionalDateRange(
            filters.lastUpdateStartDate,
            filters.lastUpdateEndDate,
          ),
          resourceSearchFilters:
            filters.resourceSearchFilters.length > 0 ? filters.resourceSearchFilters : undefined,
          missingLanguages: filters.missingLanguages,
          ...(filters.onlyDuplicates ? { onlyDuplicates: true } : {}),
          hasGlossaryViolations: true,
        },
        { signal },
      ),
    select: (data) => data.totalCount ?? 0,
    enabled: !!tenantId,
    placeholderData: keepPreviousData,
    staleTime: LANGUAGE_KEY_PAGE_STALE_TIME,
    // A failed count only hides the badge; it is not worth retrying or surfacing.
    retry: false,
  });
};

const optionalDateRange = (startDate: string, endDate: string) =>
  startDate || endDate ? { startDate, endDate } : undefined;

export const useEnforceUniqueness = () => {
  const queryClient = useQueryClient();
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useMutation({
    mutationKey: ["language-keys", "enforce-uniqueness"],
    mutationFn: () => languageManagerService.enforceUniqueness(),
    onSettled: () => {
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.languageKeys.duplicateSummary(tenantId),
      });
    },
  });
};

export const useGetBlocksLanguageKeyById = (itemId: string) => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  const enabled = Boolean(tenantId && itemId);
  return useQuery({
    queryKey: localizationQueryKeys.languageKeys.detail(tenantId, itemId),
    enabled,
    queryFn: () =>
      languageManagerService.fetchBlocksLanguageKeyById({
        itemId: itemId,
      }),
    // No interval: a translate started from the key details page polls through
    // useTranslateKeyWithPolling, and nothing else changes the key behind the page's back.
  });
};

export const useGetLanguageModules = () => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useQuery({
    queryKey: localizationQueryKeys.modules.list(tenantId),
    queryFn: () => languageManagerService.fetchBlocksLanguageModules(),
    enabled: !!tenantId,
  });
};

/** The project's languages; `enabled: false` defers the request (the export dialog asks only on step 2). */
export const useGetLanguages = (options: { enabled?: boolean } = {}) => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useQuery({
    queryKey: localizationQueryKeys.languages.list(tenantId),
    queryFn: () => languageManagerService.fetchBlocksLanguages(),
    enabled: !!tenantId && options.enabled !== false,
  });
};

export const useSaveBlocksLanguageKey = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["add-blocksLanguageKey"],
    mutationFn: languageManagerService.saveBlocksLanguageKey,
    onSuccess: (response, payload) => {
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.languageKeys.detailPrefix,
      });
      refreshLanguageKeyLists(
        queryClient,
        allViewRefreshAfterSave(response, Boolean(payload.isNewKey), [
          savedLanguageKeyRow(payload),
        ]),
      );
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.languageKeys.timelinePrefix,
      });
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.languageKeys.localizationTimelinePrefix,
      });
      void refreshPublishStatus(queryClient);
    },
  });
};

export const useSaveBlocksLanguageKeys = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["save-blocks-language-keys", "bulk"],
    mutationFn: languageManagerService.saveBlocksLanguageKeys,
    onSuccess: (response, payload) => {
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.languageKeys.detailPrefix,
      });
      const savedKeys = payload.map(savedLanguageKeyRow);
      refreshLanguageKeyLists(
        queryClient,
        allViewRefreshAfterSave(
          response,
          payload.some((key) => key.isNewKey),
          savedKeys,
        ),
      );
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.languageKeys.timelinePrefix,
      });
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.languageKeys.localizationTimelinePrefix,
      });
      void refreshPublishStatus(queryClient);
    },
  });
};

export const useSaveLanguageModule = () => {
  const queryClient = useQueryClient();
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useMutation({
    mutationKey: ["add-language-module"],
    mutationFn: languageManagerService.saveLanguageModule,
    onSuccess: (response, payload) => {
      // A new module or a new name changes the published files; a description edit does not.
      const previousName = payload.itemId
        ? queryClient
            .getQueryData<IModuleGets[]>(localizationQueryKeys.modules.list(tenantId))
            ?.find((module) => module.itemId === payload.itemId)?.moduleName
        : undefined;
      if (response?.success && (!payload.itemId || previousName !== payload.moduleName)) {
        recordStructureChange(tenantId);
      }
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.modules.all,
      });
    },
  });
};

/**
 * How long a module's key count is reused without asking the server again. The row menu fetches it
 * ahead of time so the Delete module dialog opens with it. Key edits made in this app invalidate it
 * at once (they refresh every `languageKeys` query); the limit covers changes made elsewhere.
 */
export const MODULE_KEY_COUNT_STALE_MS = 15_000;

const moduleKeyCountQuery = (tenantId: string, moduleId: string) => ({
  queryKey: localizationQueryKeys.languageKeys.countByModule(tenantId, moduleId),
  queryFn: () =>
    languageManagerService.fetchBlocksLanguageKey({
      pageNumber: 0,
      pageSize: 1,
      searchKey: "",
      moduleIds: [moduleId],
      isPartiallyTranslated: false,
      sortProperty: "KeyName",
      isDescending: false,
    }),
  staleTime: MODULE_KEY_COUNT_STALE_MS,
});

export const useGetModuleKeyCount = (moduleId: string) => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useQuery({
    ...moduleKeyCountQuery(tenantId, moduleId),
    select: (data) => data.totalCount,
    enabled: !!moduleId,
  });
};

/** Fetches a module's key count ahead of time (e.g. when its row menu opens). Errors are ignored here; the dialog retries. */
export const usePrefetchModuleKeyCount = () => {
  const queryClient = useQueryClient();
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useCallback(
    (moduleId: string) => {
      if (!moduleId) return;
      // Reuses a count that is still fresh and fetches otherwise.
      queryClient.query(moduleKeyCountQuery(tenantId, moduleId)).catch(noop);
    },
    [queryClient, tenantId],
  );
};

export const useDeleteLanguageModule = () => {
  const queryClient = useQueryClient();
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useMutation({
    mutationKey: ["language-module", "delete"],
    mutationFn: (payload: IDeleteModuleRequest) =>
      languageManagerService.deleteLanguageModule(payload),
    onSuccess: (data, payload) => {
      if (data?.isSuccess) recordStructureChange(tenantId);
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.modules.all,
      });
      // Deleting a module can clear a duplicate module name, even when it has no keys.
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.languageKeys.duplicateSummaryPrefix,
      });
      if (payload.targetModuleId || payload.deleteKeys) {
        refreshLanguageKeyLists(queryClient, "reset");
        queryClient.invalidateQueries({
          queryKey: localizationQueryKeys.languageKeys.detailPrefix,
        });
        queryClient.invalidateQueries({
          queryKey: localizationQueryKeys.languageKeys.timelinePrefix,
        });
        queryClient.invalidateQueries({
          queryKey: localizationQueryKeys.languageKeys.localizationTimelinePrefix,
        });
      }
      void refreshPublishStatus(queryClient);
    },
  });
};

export const useTagGlossary = () => {
  const queryClient = useQueryClient();
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useMutation({
    mutationKey: ["language-module", "tag-glossary"],
    mutationFn: (payload: Parameters<typeof languageManagerService.tagGlossary>[0]) =>
      languageManagerService.tagGlossary({
        ...payload,
        projectKey: payload.projectKey ?? tenantId,
      }),
    onSuccess: () => {
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.modules.all,
      });
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.glossaries.all,
      });
      // View Details and module details read the module's glossaries from this prefix.
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.glossaries.modulePrefix,
      });
    },
  });
};

/** The project's modules; `enabled: false` defers the request (the export dialog asks only for "Selected modules"). */
export function useGetLanguageModule(projectKey: string, options: { enabled?: boolean } = {}) {
  return useQuery({
    queryKey: localizationQueryKeys.modules.list(projectKey),
    queryFn: () => languageManagerService.fetchBlocksLanguageModules(),
    enabled: !!projectKey && options.enabled !== false,
  });
}

export const useTranslateAll = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["translate-all"],
    mutationFn: languageManagerService.translateAll,
    onSuccess: () => {
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.languageKeys.detailPrefix,
      });
      refreshLanguageKeyLists(queryClient, "keep");
      void refreshPublishStatus(queryClient);
    },
  });
};

export const useTranslateKey = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["translate-key"],
    mutationFn: languageManagerService.translateKey,
    onSuccess: () => {
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.languageKeys.detailPrefix,
      });
      refreshLanguageKeyLists(queryClient, "keep");
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.languageKeys.timelinePrefix,
      });
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.languageKeys.localizationTimelinePrefix,
      });
      void refreshPublishStatus(queryClient);
    },
  });
};

/** How often a pending single-key translation is checked. */
export const KEY_TRANSLATION_POLL_INTERVAL_MS = 3_000;
/** Checks per key before giving up (120 s at the interval above). */
export const KEY_TRANSLATION_POLL_MAX_ATTEMPTS = 40;

/** A key whose translation was requested; done once its server `lastUpdateDate` moves on. */
export type KeyTranslationJob = { keyId: string; baselineLastUpdateDate: string };
export type KeyTranslationOutcome = "done" | "timedOut";

/**
 * The baseline for a single-key translate, fetched just before the request. It always comes from a
 * fresh Key/Get, never from a list row: the All view stamps edited rows with the browser's clock.
 * Returns null when no job should be registered: the fetch failed, or the key has no text in the
 * default language (the server skips such a key, so its date would never change).
 */
export const fetchKeyTranslationBaseline = async (
  queryClient: QueryClient,
  tenantId: string,
  keyId: string,
  defaultLanguageCode: string,
): Promise<KeyTranslationJob | null> => {
  try {
    const key = await queryClient.query({
      queryKey: localizationQueryKeys.languageKeys.detail(tenantId, keyId),
      queryFn: () => languageManagerService.fetchBlocksLanguageKeyById({ itemId: keyId }),
      staleTime: 0,
    });
    const hasDefaultText = key?.resources?.some(
      (resource) => resource.culture === defaultLanguageCode && !!resource.value?.trim(),
    );
    if (!hasDefaultText || !key.lastUpdateDate) return null;
    return { keyId, baselineLastUpdateDate: key.lastUpdateDate };
  } catch {
    return null;
  }
};

interface KeyPollEntry {
  baselineLastUpdateDate: string;
  attempts: number;
  timer: ReturnType<typeof setTimeout> | null;
  inFlight: boolean;
}

/**
 * Polls each pending single-key translation with its own schedule and attempt count. A job is done
 * when the key's server `lastUpdateDate` differs from its baseline; the loaded rows are then
 * replaced and `onSettled(keyId, "done", key)` is called. After
 * {@link KEY_TRANSLATION_POLL_MAX_ATTEMPTS} checks it calls `onSettled(keyId, "timedOut")` and stops.
 *
 * Re-renders and a changing `onSettled` never restart a schedule: the effect follows only the set
 * of jobs (their IDs and baselines) and the tenant. A job that comes back with a new baseline (the
 * key was translated again) starts a fresh schedule with a fresh attempt count.
 * `checkNow()` checks every pending job once (e.g. on a completion event).
 */
export const useTranslateKeyWithPolling = (
  jobs: readonly KeyTranslationJob[],
  tenantId: string,
  onSettled: (keyId: string, outcome: KeyTranslationOutcome, key?: IBlocksLanguageKey) => void,
): { checkNow: () => void } => {
  const queryClient = useQueryClient();
  const entriesRef = useRef(new Map<string, KeyPollEntry>());
  const pollRef = useRef<((keyId: string, entry: KeyPollEntry) => void) | null>(null);
  // The baseline is part of the signature: a key that is translated again gets a new baseline,
  // and its schedule has to start over with it.
  const jobsKey = jobs
    .map((job) => `${job.keyId}:${job.baselineLastUpdateDate}`)
    .sort((a, b) => a.localeCompare(b))
    .join("|");

  const getJobs = useEffectEvent(() => jobs);
  const settle = useEffectEvent(
    (keyId: string, outcome: KeyTranslationOutcome, key?: IBlocksLanguageKey) => {
      if (outcome === "done" && key) {
        refreshLanguageKeyLists(queryClient, replaceLanguageKeyRows([key]));
        queryClient.invalidateQueries({
          queryKey: localizationQueryKeys.languageKeys.detailPrefix,
        });
      }
      if (key) onSettled(keyId, outcome, key);
      else onSettled(keyId, outcome);
    },
  );

  useEffect(() => {
    const entries = entriesRef.current;

    const poll = async (keyId: string, entry: KeyPollEntry) => {
      if (entry.timer) clearTimeout(entry.timer);
      entry.timer = null;
      entry.attempts += 1;
      entry.inFlight = true;
      let key: IBlocksLanguageKey | undefined;
      try {
        key = await languageManagerService.fetchBlocksLanguageKeyById({ itemId: keyId });
      } catch {
        // A failed check counts as an attempt; polling goes on until the cap.
      }
      entry.inFlight = false;
      // Removed meanwhile (settled by another check, dropped by the caller, or unmounted).
      if (entries.get(keyId) !== entry) return;

      if (key?.lastUpdateDate && key.lastUpdateDate !== entry.baselineLastUpdateDate) {
        entries.delete(keyId);
        settle(keyId, "done", key);
        return;
      }
      if (entry.attempts >= KEY_TRANSLATION_POLL_MAX_ATTEMPTS) {
        entries.delete(keyId);
        settle(keyId, "timedOut");
        return;
      }
      entry.timer = setTimeout(() => void poll(keyId, entry), KEY_TRANSLATION_POLL_INTERVAL_MS);
    };
    pollRef.current = (keyId, entry) => void poll(keyId, entry);

    const current = tenantId ? getJobs() : [];
    const currentIds = new Set(current.map((job) => job.keyId));
    for (const [keyId, entry] of entries) {
      if (currentIds.has(keyId)) continue;
      if (entry.timer) clearTimeout(entry.timer);
      entries.delete(keyId);
    }
    for (const job of current) {
      const existing = entries.get(job.keyId);
      if (existing) {
        if (existing.baselineLastUpdateDate === job.baselineLastUpdateDate) continue;
        // The key was translated again with a new baseline: the old schedule would settle on the
        // previous job's change and would spend the previous job's attempts.
        if (existing.timer) clearTimeout(existing.timer);
        entries.delete(job.keyId);
      }
      const entry: KeyPollEntry = {
        baselineLastUpdateDate: job.baselineLastUpdateDate,
        attempts: 0,
        timer: null,
        inFlight: false,
      };
      entry.timer = setTimeout(() => void poll(job.keyId, entry), KEY_TRANSLATION_POLL_INTERVAL_MS);
      entries.set(job.keyId, entry);
    }
  }, [jobsKey, tenantId]);

  // Timers outlive job changes on purpose; they are cleared only on unmount.
  useEffect(() => {
    const entries = entriesRef.current;
    return () => {
      for (const entry of entries.values()) {
        if (entry.timer) clearTimeout(entry.timer);
      }
      entries.clear();
    };
  }, []);

  const checkNow = useCallback(() => {
    for (const [keyId, entry] of entriesRef.current) {
      if (!entry.inFlight) pollRef.current?.(keyId, entry);
    }
  }, []);

  return { checkNow };
};

export const useSaveLanguage = () => {
  const queryClient = useQueryClient();
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useMutation({
    mutationKey: ["add-language"],
    mutationFn: languageManagerService.saveLanguage,
    onSuccess: (response) => {
      if (response?.success) recordStructureChange(tenantId);
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.languages.all,
      });
    },
  });
};

/**
 * A delete's response plus whether it reset the All view on screen (client-only, never sent): the
 * page then scrolls to the top and clears the selection. The lists are refreshed inside the
 * mutation, so the result says so itself rather than the page reading a cache the reload may
 * already have refilled.
 */
export type WithAllViewReset<TResponse> = TResponse & { allViewReset?: boolean };

export const useDeleteLanguageKey = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["language-key", "delete"],
    mutationFn: async (payload: {
      itemId: string;
    }): Promise<WithAllViewReset<IBaseMutationResponse>> => {
      const response = await languageManagerService.deleteLanguageKey(payload);
      const { resetActiveAllView } = refreshLanguageKeyLists(
        queryClient,
        response?.isSuccess ? removeLanguageKeyRows([payload.itemId]) : "keep",
      );
      void refreshPublishStatus(queryClient);
      return { ...response, allViewReset: resetActiveAllView };
    },
  });
};

export const useDeleteLanguageKeys = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["language-keys", "bulk-delete"],
    mutationFn: async (
      payload: IDeleteKeysPayload,
    ): Promise<WithAllViewReset<IBulkKeyActionResponse>> => {
      const response = await languageManagerService.deleteLanguageKeys(payload);
      // A filter-form delete names no rows; the All view reloads instead.
      const allView = "itemIds" in payload ? removeLanguageKeyRows(payload.itemIds) : "reset";
      const { resetActiveAllView } = refreshLanguageKeyLists(
        queryClient,
        response?.isSuccess ? allView : "keep",
      );
      void refreshPublishStatus(queryClient);
      return { ...response, allViewReset: resetActiveAllView };
    },
  });
};

export const useTranslateLanguageKeys = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["translate-keys", "bulk"],
    mutationFn: languageManagerService.translateLanguageKeys,
    onSuccess: () => {
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.languageKeys.detailPrefix,
      });
      refreshLanguageKeyLists(queryClient, "keep");
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.languageKeys.timelinePrefix,
      });
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.languageKeys.localizationTimelinePrefix,
      });
      void refreshPublishStatus(queryClient);
    },
  });
};

export const useDeleteLanguage = () => {
  const queryClient = useQueryClient();
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useMutation({
    mutationKey: ["language-config", "delete"],
    mutationFn: (payload: { languageName: string }) =>
      languageManagerService.deleteLanguage(payload),
    onSuccess: (response, variables) => {
      if (response?.isSuccess) recordStructureChange(tenantId);
      queryClient.setQueryData<ILanguageConfig[]>(
        localizationQueryKeys.languages.list(tenantId),
        (currentLanguages) =>
          currentLanguages?.filter(
            (language) => language.languageName !== variables.languageName,
          ) ?? currentLanguages,
      );
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.languages.all,
      });
    },
  });
};

export const useSetDefaultLanguage = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["language-config", "set-default"],
    mutationFn: (payload: Parameters<typeof languageManagerService.setDefault>[0]) =>
      languageManagerService.setDefault({
        ...payload,
      }),
    onSuccess: () => {
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.languages.all,
      });
    },
  });
};

export const useGenerateUilmFile = () => {
  return useMutation({
    mutationKey: ["add-language"],
    mutationFn: languageManagerService.generateUilmFile,
    onSuccess: () => {},
  });
};

export const useGetTranslationSuggestion = () => {
  return useMutation({
    mutationKey: ["get-translation-suggestion"],
    mutationFn: languageManagerService.getTranslationSuggestion,
    onSuccess: () => {},
  });
};

export const useImportLanguageFile = () => {
  return useMutation({
    mutationKey: ["import-language-file"],
    mutationFn: languageManagerService.importLanguageFile,
    onSuccess: () => {},
  });
};

/** Starts the background review of an uploaded import file; writes nothing (#305 §6.3). */
export const usePreviewLanguageImport = () =>
  useMutation({
    mutationKey: ["preview-language-import"],
    mutationFn: languageManagerService.previewLanguageImport,
  });

/** Reads a review's status; the dialog calls it every 3 s while `analysing` (#305 §6.9). */
export const useGetLanguageImportReview = () =>
  useMutation({
    mutationKey: ["get-language-import-review"],
    mutationFn: languageManagerService.getLanguageImportReview,
  });

/** Reads the caller's newest open review when the dialog opens (#305 §6.9). */
export const useGetOpenLanguageImportReview = () =>
  useMutation({
    mutationKey: ["get-open-language-import-review"],
    mutationFn: languageManagerService.getOpenLanguageImportReview,
  });

/** Cancels a review that is being analysed (#305 §6.9). */
export const useCancelLanguageImportReview = () =>
  useMutation({
    mutationKey: ["cancel-language-import-review"],
    mutationFn: languageManagerService.cancelLanguageImportReview,
  });

/**
 * One page of a review's key rows. A review never changes, so a page is never refetched; the previous
 * page stays on screen while the next one loads.
 */
export const useLanguageImportReviewKeys = (
  request: ILanguageImportReviewKeysRequest,
  { enabled }: { enabled: boolean },
) =>
  useQuery({
    queryKey: [
      "language-import-review-keys",
      request.reviewId,
      request.page,
      request.pageSize,
      request.status,
      request.moduleName,
      request.search,
    ],
    queryFn: ({ signal }) => languageManagerService.getLanguageImportReviewKeys(request, { signal }),
    enabled,
    placeholderData: keepPreviousData,
    staleTime: Infinity,
    retry: false,
  });

export const useSaveLanguageKeyUilmExport = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["save-language-key-uilm-export"],
    mutationFn: (payload: IKeyUilmExport) =>
      languageManagerService.saveLanguageKeyUilmExport(payload),
    onSuccess: () => {
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.exportHistory.all,
      });
    },
  });
};

export const useGetLanguageKeysTimeline = (pageNumber: number, pageSize: number, keyId: string) => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  const enabled = Boolean(tenantId && keyId);
  return useQuery({
    queryKey: localizationQueryKeys.languageKeys.timeline(tenantId, pageNumber, pageSize, keyId),
    enabled,
    queryFn: () =>
      languageManagerService.getKeysTimeline({
        pageNumber: pageNumber,
        pageSize: pageSize,
        keyId,
      }),
  });
};

export const useGetExportHistory = (
  pageNumber: number,
  pageSize: number,
  projectKey: string,
  filters: ExportHistoryFilters,
) => {
  return useQuery({
    queryKey: localizationQueryKeys.exportHistory.list(
      projectKey,
      pageNumber,
      pageSize,
      filters?.searchText ?? "",
      filters?.startDate ?? "",
      filters?.endDate ?? "",
    ),
    queryFn: () =>
      languageManagerService.getExportHistory({
        pageNumber,
        pageSize,
        filters,
      }),
    // Refreshes only while a shown export is still running, and never while the tab is hidden (SPEC24 C12).
    refetchInterval: (query) =>
      query.state.data?.uilmExportedFiles?.some((file) => file.status === "InProgress")
        ? EXPORT_HISTORY_REFRESH_MS
        : false,
    refetchIntervalInBackground: false,
  });
};

/** How often Export History refreshes while an export on the page is in progress. */
export const EXPORT_HISTORY_REFRESH_MS = 5_000;

export const useRevertKeyTimeline = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["revert-uilm-key-timeline"],
    mutationFn: (payload: { itemId: string }) => languageManagerService.revertKeyTimeline(payload),
    onSuccess: () => {
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.languageKeys.timelinePrefix,
      });
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.languageKeys.localizationTimelinePrefix,
      });
      void refreshPublishStatus(queryClient);
    },
  });
};

export const useGetLocalizationTimeline = (
  pageNumber: number,
  pageSize: number,
  filters?: {
    userId?: string;
    logFrom?: string;
    logFromValues?: string[];
    excludeLogFromValues?: string[];
    createDateRange?: { startDate?: string; endDate?: string };
  },
) => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useQuery({
    queryKey: localizationQueryKeys.languageKeys.localizationTimeline(
      tenantId,
      pageNumber,
      pageSize,
      filters?.userId ?? "",
      filters?.logFrom ?? "",
      filters?.logFromValues ?? [],
      filters?.excludeLogFromValues ?? [],
      filters?.createDateRange?.startDate ?? "",
      filters?.createDateRange?.endDate ?? "",
    ),
    queryFn: () =>
      languageManagerService.getLocalizationTimeline({
        pageNumber,
        pageSize,
        userId: filters?.userId,
        logFrom: filters?.logFrom,
        logFromValues: filters?.logFromValues,
        excludeLogFromValues: filters?.excludeLogFromValues,
        createDateRange: filters?.createDateRange,
      }),
  });
};

export const useGetTimelineByOperationId = (
  operationId: string,
  pageNumber: number,
  pageSize: number,
) => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useQuery({
    queryKey: localizationQueryKeys.languageKeys.timelineByOperation(
      tenantId,
      operationId,
      pageNumber,
      pageSize,
    ),
    queryFn: () =>
      languageManagerService.getTimelineByOperationId({
        operationId,
        pageNumber,
        pageSize,
      }),
    enabled: !!operationId,
  });
};

// Glossary hooks

export const useGetGlossaries = (
  pageNumber: number,
  pageSize: number,
  searchText?: string,
  filters: Omit<IGlossaryFilters, "missingTranslation"> = {},
) => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useQuery({
    queryKey: localizationQueryKeys.glossaries.list(
      tenantId,
      pageNumber,
      pageSize,
      searchText ?? "",
      filters,
    ),
    queryFn: () =>
      languageManagerService.fetchGlossaries({
        pageNumber,
        pageSize,
        searchText,
        ...(filters.rule && { rule: filters.rule }),
        ...(filters.status && { status: filters.status }),
        ...(filters.language && { language: filters.language }),
        ...(filters.type && { type: filters.type }),
        ...(filters.scope && { scope: filters.scope }),
        ...(filters.sortBy && { sortBy: filters.sortBy }),
        ...(filters.sortDescending !== undefined && { sortDescending: filters.sortDescending }),
      }),
    staleTime: 0,
    refetchOnMount: true,
  });
};

export const useSaveGlossary = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["save-glossary"],
    mutationFn: languageManagerService.saveGlossary,
    onSuccess: () => {
      GLOSSARY_CACHE_PREFIXES.forEach((queryKey) => queryClient.invalidateQueries({ queryKey }));
      refreshKeysAfterGlossaryChange(queryClient);
    },
  });
};

export const useGetGlobalGlossaries = () => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useQuery({
    queryKey: localizationQueryKeys.glossaries.global(tenantId),
    queryFn: () => fetchScopedGlossaries({ isGlobal: true }),
    staleTime: 0,
    refetchOnMount: true,
  });
};

export const useGetModuleGlossaries = (moduleId: string) => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useQuery({
    queryKey: localizationQueryKeys.glossaries.module(tenantId, moduleId),
    queryFn: () => fetchScopedGlossaries({ moduleId }),
    enabled: !!moduleId && !!tenantId,
    staleTime: 0,
    refetchOnMount: true,
  });
};

export const MODULE_GLOSSARIES_PAGE_SIZE = 100;
export const MODULE_GLOSSARIES_MAX_PAGES = 50;

/**
 * Every glossary tagged to a module. `Module/TagGlossary` treats its request as the complete
 * list and untags whatever is missing, so a tagging seed must never be a partial page (A8).
 * Pages until `totalCount` is reached or a page is short, de-duplicated by itemId, at most
 * 50 pages.
 */
export const fetchAllModuleGlossaries = async (moduleId: string): Promise<IGlossary[]> =>
  (await fetchScopedGlossaries({ moduleId })).items;

/** Every global glossary, or every glossary of one module, 100 per page up to 50 pages. */
export const fetchScopedGlossaries = async (
  filter: { isGlobal: true } | { moduleId: string },
): Promise<IGetGlossariesResponse> => {
  const byId = new Map<string, IGlossary>();
  let loaded = 0;
  let totalCount = 0;
  for (let pageNumber = 0; pageNumber < MODULE_GLOSSARIES_MAX_PAGES; pageNumber++) {
    const page = await languageManagerService.fetchGlossaries({
      pageNumber,
      pageSize: MODULE_GLOSSARIES_PAGE_SIZE,
      ...filter,
    });
    const items = page?.items ?? [];
    for (const item of items) {
      if (!byId.has(item.itemId)) byId.set(item.itemId, item);
    }
    loaded += items.length;
    totalCount = page?.totalCount ?? 0;
    if (items.length < MODULE_GLOSSARIES_PAGE_SIZE || loaded >= totalCount) break;
  }
  return { items: [...byId.values()], totalCount: Math.max(totalCount, byId.size) };
};

export const useGetAllModuleGlossaries = (moduleId: string) => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useQuery({
    // Under `modulePrefix`, so tagging and glossary writes refresh it.
    queryKey: [...localizationQueryKeys.glossaries.module(tenantId, moduleId), "all-pages"],
    queryFn: () => fetchAllModuleGlossaries(moduleId),
    enabled: !!moduleId && !!tenantId,
    staleTime: 0,
    refetchOnMount: true,
    retry: false,
  });
};

/** The server's cap; View Details shows the first few and "+N more". */
export const SUGGESTED_GLOSSARIES_MAX = 20;

export const useGetSuggestedGlossaries = (itemId: string, enabled: boolean) => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useQuery({
    queryKey: localizationQueryKeys.glossaries.suggested(tenantId, itemId),
    queryFn: () =>
      languageManagerService.getSuggestedGlossaries({
        itemId,
        maxResults: SUGGESTED_GLOSSARIES_MAX,
      }),
    enabled: enabled && !!itemId && !!tenantId,
    staleTime: 0,
  });
};

export const useSearchGlossaries = (searchText: string, enabled: boolean) => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useQuery({
    queryKey: localizationQueryKeys.glossaries.search(tenantId, searchText),
    queryFn: () =>
      languageManagerService.fetchGlossaries({
        pageNumber: 0,
        pageSize: 10,
        searchText: searchText || undefined,
      }),
    enabled: enabled && !!tenantId,
    staleTime: 0,
  });
};

export const useGetGlossaryById = (itemId: string) => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useQuery({
    queryKey: localizationQueryKeys.glossaries.detail(tenantId, itemId),
    queryFn: () =>
      languageManagerService.getGlossaryById({
        itemId,
      }),
    enabled: !!itemId && !!tenantId,
    staleTime: 0,
  });
};

/**
 * Returns a function that refetches one glossary from the server, bypassing the cache, and
 * stores the result as that glossary's detail data (so an open details page shows it too).
 */
export const useFetchLatestGlossary = () => {
  const queryClient = useQueryClient();
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return (itemId: string) =>
    queryClient.query({
      queryKey: localizationQueryKeys.glossaries.detail(tenantId, itemId),
      queryFn: () => languageManagerService.getGlossaryById({ itemId }),
      staleTime: 0,
    });
};

/**
 * `GET Glossary/History` (SPEC41): one term's history (`glossaryId`, with its `lastApproval`) or the project's.
 * Always fetched fresh, like the term itself; the previous page stays on screen while a new page or filter loads.
 */
export const useGetGlossaryHistory = (params: GlossaryHistoryParams, enabled = true) => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useQuery({
    queryKey: localizationQueryKeys.glossaries.history(tenantId, params),
    queryFn: () => languageManagerService.getGlossaryHistory(params),
    enabled: enabled && !!tenantId,
    staleTime: 0,
    // Only the same term's (or the project's) previous page: another term's history is never shown in its place.
    placeholderData: (previousData, previousQuery) =>
      historyScope(previousQuery?.queryKey) === (params.glossaryId ?? "") ? previousData : undefined,
  });
};

/** The `glossaryId` of a history query key ("" for the project's history). */
const historyScope = (queryKey: readonly unknown[] | undefined): string | undefined => {
  const params = queryKey?.[3];
  if (typeof params !== "string") return undefined;
  try {
    return (JSON.parse(params) as GlossaryHistoryParams).glossaryId ?? "";
  } catch {
    return undefined;
  }
};

/**
 * `POST Glossary/Restore` (SPEC41 H7). A restore is a save of the term, so on success it refreshes what
 * `useSaveGlossary` refreshes: every glossary cache (the term, under `detailPrefix` its history too, and the lists)
 * and the key lists that show glossary issues. A refused restore (thrown `HttpError`) refreshes nothing.
 */
export const useRestoreGlossaryVersion = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["restore-glossary-version"],
    mutationFn: (body: IRestoreGlossaryVersionRequest) =>
      languageManagerService.restoreGlossaryVersion(body),
    onSuccess: () => {
      GLOSSARY_CACHE_PREFIXES.forEach((queryKey) => queryClient.invalidateQueries({ queryKey }));
      refreshKeysAfterGlossaryChange(queryClient);
    },
  });
};

/** `Glossary/GetByIds` accepts at most this many ids per call. */
export const GLOSSARY_BY_IDS_MAX = 100;

const chunkIds = (itemIds: string[]): string[][] => {
  const unique = [...new Set(itemIds.filter(Boolean))];
  const chunks: string[][] = [];
  for (let index = 0; index < unique.length; index += GLOSSARY_BY_IDS_MAX) {
    chunks.push(unique.slice(index, index + GLOSSARY_BY_IDS_MAX));
  }
  return chunks;
};

export interface GlossaryByIdResolution {
  glossaries: IGlossary[];
  /** Ids the server did not return (deleted, other tenant) or whose chunk failed. */
  failedIds: string[];
}

const byIdsQueries = (tenantId: string, itemIds: string[], enabled: boolean) =>
  chunkIds(itemIds).map((ids) => ({
    queryKey: localizationQueryKeys.glossaries.byIds(tenantId, ids),
    queryFn: async () => (await languageManagerService.getGlossariesByIds({ itemIds: ids })).items,
    enabled: enabled && !!tenantId,
    staleTime: 0,
    retry: false,
  }));

/**
 * Resolves glossaries in request order. Settled chunks only: an id still loading is neither
 * resolved nor failed.
 */
const combineGlossaryResolution = (
  results: { status: string; data?: IGlossary[] }[],
  itemIds: string[],
): GlossaryByIdResolution => {
  const byId = new Map<string, IGlossary>();
  const settledIds = new Set<string>();
  const chunks = chunkIds(itemIds);
  results.forEach((result, index) => {
    if (result.status === "pending") return;
    chunks[index]?.forEach((id) => settledIds.add(id));
    result.data?.forEach((glossary) => byId.set(glossary.itemId, glossary));
  });
  const ids = [...new Set(itemIds.filter(Boolean))];
  return {
    glossaries: ids.flatMap((id) => {
      const glossary = byId.get(id);
      return glossary ? [glossary] : [];
    }),
    failedIds: ids.filter((id) => settledIds.has(id) && !byId.has(id)),
  };
};

/**
 * The glossaries with these ids, via `GET Glossary/GetByIds` in chunks of at most 100 (H8).
 * Ids the server leaves out (deleted) are skipped without an error (C7).
 */
export const useGetGlossariesByIds = (itemIds: string[], enabled: boolean) => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useQueries({
    queries: byIdsQueries(tenantId, itemIds, enabled),
    combine: (results) => combineGlossaryResolution(results, itemIds).glossaries,
  });
};

/** `useGetGlossariesByIds` plus the ids that failed to resolve (same queries and cache). */
export const useResolveGlossariesByIds = (itemIds: string[], enabled: boolean) => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useQueries({
    queries: byIdsQueries(tenantId, itemIds, enabled),
    combine: (results) => combineGlossaryResolution(results, itemIds),
  });
};

export const useGetKeysByGlossaryId = (
  glossaryId: string,
  pageNumber: number,
  pageSize: number,
  filters: { searchKey?: string; moduleIds?: string[]; glossaryModuleIds?: string[] } = {},
  enabled = true,
) => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useQuery({
    queryKey: localizationQueryKeys.languageKeys.byGlossary(
      tenantId,
      glossaryId,
      pageNumber,
      pageSize,
      filters,
    ),
    queryFn: () =>
      languageManagerService.fetchBlocksLanguageKey({
        pageNumber,
        pageSize,
        searchKey: filters.searchKey ?? "",
        moduleIds: filters.moduleIds ?? [],
        isPartiallyTranslated: false,
        sortProperty: "KeyName",
        isDescending: false,
        glossaryId,
        ...(filters.glossaryModuleIds?.length && { glossaryModuleIds: filters.glossaryModuleIds }),
      }),
    enabled: enabled && !!glossaryId && !!tenantId,
    staleTime: 0,
    refetchOnMount: true,
  });
};

const glossaryUsageQuery = (tenantId: string, glossaryId: string, enabled: boolean) => ({
  queryKey: localizationQueryKeys.glossaries.usage(tenantId, glossaryId),
  queryFn: () => languageManagerService.getGlossaryUsage({ itemId: glossaryId, pageSize: 1 }),
  enabled: enabled && !!glossaryId && !!tenantId,
  staleTime: 0,
  refetchOnMount: true as const,
  retry: false,
});

export const useGetGlossaryUsageCount = (glossaryId: string, enabled = true) => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useQuery({
    ...glossaryUsageQuery(tenantId, glossaryId, enabled),
    select: (usage) => usage?.keyCount ?? 0,
  });
};

/** The same `Usage?pageSize=1` request, with its `moduleIds` ("used by N keys in M modules"). */
export const useGetGlossaryUsage = (glossaryId: string, enabled = true) => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useQuery(glossaryUsageQuery(tenantId, glossaryId, enabled));
};

/** Every glossary cache a term write can change (the delete cascade's six prefixes). */
export const GLOSSARY_CACHE_PREFIXES = [
  localizationQueryKeys.glossaries.all,
  localizationQueryKeys.glossaries.globalPrefix,
  localizationQueryKeys.glossaries.modulePrefix,
  localizationQueryKeys.glossaries.searchPrefix,
  localizationQueryKeys.glossaries.detailPrefix,
  localizationQueryKeys.glossaries.suggestedPrefix,
] as const;

export type GlossaryCascadeResult =
  { status: "deleted" } | { status: "delete-failed"; errors: unknown };

export interface GlossaryCascadeVariables {
  glossaryId: string;
}

/**
 * Deletes the glossary. `Glossary/Delete` removes the glossary id from every key on the
 * server before deleting, so this only refreshes every glossary and key cache that the
 * server-side cleanup touched.
 */
export const useDeleteGlossaryWithCascade = () => {
  const queryClient = useQueryClient();
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";

  const invalidateKeys = (deletedGlossaryId?: string) => {
    refreshLanguageKeyLists(
      queryClient,
      deletedGlossaryId ? removeGlossaryFromLanguageKeyRows(deletedGlossaryId) : "keep",
    );
    queryClient.invalidateQueries({ queryKey: localizationQueryKeys.languageKeys.detailPrefix });
  };

  const invalidateGlossaries = () => {
    GLOSSARY_CACHE_PREFIXES.forEach((queryKey) => queryClient.invalidateQueries({ queryKey }));
  };

  return useMutation({
    mutationKey: ["glossary", "delete-with-cascade"],
    mutationFn: async ({
      glossaryId,
    }: GlossaryCascadeVariables): Promise<GlossaryCascadeResult> => {
      if (!tenantId) {
        throw new Error(tStatic("localization.glossary", "USE_LANGUAGE_MANAGER.NO_PROJECT_SELECTED"));
      }

      const deleteResponse = await languageManagerService.deleteGlossary({ itemId: glossaryId });
      if (!deleteResponse?.isSuccess) {
        return { status: "delete-failed", errors: deleteResponse?.errors };
      }
      return { status: "deleted" };
    },
    // Also after a failure: "not found" means it is already gone, and a delete that failed after
    // untagging has changed keys.
    onSettled: (result, _error, { glossaryId }) => {
      invalidateGlossaries();
      invalidateKeys(result?.status === "deleted" ? glossaryId : undefined);
      refreshKeysAfterGlossaryChange(queryClient);
    },
  });
};

/** The AI model setting exists for the console only while the runtime flag is exactly "true" (spec #375 §6.4). */
const isAiModelSelectionEnabled = () =>
  getRuntimeEnv("BLOCKS_LOCALIZATION_AI_MODEL_SELECTION") === "true";

/** Query keys of the project's AI model setting, per project. */
export const aiModelQueryKeys = {
  models: (tenantId: string) => ["localization-ai-models", tenantId] as const,
  settingsAll: ["localization-ai-settings"] as const,
  settings: (tenantId: string) => ["localization-ai-settings", tenantId] as const,
};

export const useGetAiModels = () => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useQuery({
    queryKey: aiModelQueryKeys.models(tenantId),
    queryFn: () => languageManagerService.getAiModels(),
    enabled: !!tenantId && isAiModelSelectionEnabled(),
  });
};

export const useGetAiSettings = () => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useQuery({
    queryKey: aiModelQueryKeys.settings(tenantId),
    queryFn: () => languageManagerService.getAiSettings(),
    enabled: !!tenantId && isAiModelSelectionEnabled(),
    staleTime: 0,
    refetchOnMount: true,
  });
};

export const useSaveAiSettings = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: ["save-localization-ai-settings"],
    mutationFn: (payload: { modelId: string | null }) => languageManagerService.saveAiSettings(payload),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: aiModelQueryKeys.settingsAll });
    },
  });
};

export const useGetWebhook = () => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useQuery({
    queryKey: localizationQueryKeys.webhook.detail(tenantId),
    queryFn: () => languageManagerService.getWebhook(),
    enabled: !!tenantId,
    staleTime: 0,
    refetchOnMount: true,
  });
};

export const useSaveWebhook = () => {
  const queryClient = useQueryClient();
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  return useMutation({
    mutationKey: ["save-webhook"],
    mutationFn: (payload: Parameters<typeof languageManagerService.saveWebhook>[0]) =>
      languageManagerService.saveWebhook({
        ...payload,
        projectKey: payload.projectKey ?? tenantId,
      }),
    onSuccess: () => {
      queryClient.invalidateQueries({
        queryKey: localizationQueryKeys.webhook.all,
      });
    },
  });
};
