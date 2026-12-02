import type { InfiniteData, QueryClient, QueryKey } from "@tanstack/react-query";
import { localizationQueryKeys } from "@/modules/localization/constants/query-keys";
import type {
  IBlocksLanguageKey,
  IBlocksLanguageKeyResponse,
  ISaveBlocksLanguageKeyPayload,
} from "@/modules/localization/models/language";

/** Rewrites the loaded rows of the All view, e.g. to replace an edited key or drop deleted ones. */
export type LanguageKeyRowsPatch = (keys: IBlocksLanguageKey[]) => IBlocksLanguageKey[];

/** A patch that drops deleted rows; it carries the IDs that were deleted, loaded or not. */
export type LanguageKeyRowsRemoval = LanguageKeyRowsPatch & {
  readonly removedItemIds: ReadonlySet<string>;
};

const isRowRemoval = (patch: LanguageKeyRowsPatch): patch is LanguageKeyRowsRemoval =>
  "removedItemIds" in patch;

/**
 * How a mutation affects the All view: `patch` applies a change it already knows to the loaded rows,
 * `keep` leaves them (nothing visible changed yet), `reset` reloads from the first chunk.
 */
export type AllViewRefresh = "reset" | "keep" | LanguageKeyRowsPatch;

const isAllViewQuery = (queryKey: QueryKey) =>
  queryKey[1] === localizationQueryKeys.languageKeys.infinitePrefix[1];

/** What {@link refreshLanguageKeyLists} did to the All view. */
export interface LanguageKeyListsRefresh {
  /** An All-view query on screen was reset, so it reloads from its first chunk. */
  resetActiveAllView: boolean;
}

/**
 * Refreshes key lists after a mutation. Paged lists are invalidated exactly as before. The All view is
 * never invalidated, because refetching it would re-request every loaded chunk (up to 50 calls);
 * it is patched, kept or reset to its first chunk instead.
 *
 * A delete ({@link removeLanguageKeyRows}) resets a query from its first chunk, instead of patching
 * it, whenever the rows or the total it would be left with can be wrong:
 * - the duplicates list, which is chunked by page number: a delete shifts the server's offsets, and
 *   can drop the deleted key's twin from the list, so it is reset when rows went or it is on screen;
 * - a query on screen that had not loaded every deleted key (its chunk was evicted), since the
 *   loaded rows alone can't say how far its total drops;
 * - a query whose every loaded row went, which has nothing left to scroll to load the rest.
 */
export const refreshLanguageKeyLists = (
  queryClient: QueryClient,
  allView: AllViewRefresh,
): LanguageKeyListsRefresh => {
  void queryClient.invalidateQueries({
    queryKey: localizationQueryKeys.languageKeys.all,
    predicate: (query) => !isAllViewQuery(query.queryKey),
  });

  if (allView === "keep") return { resetActiveAllView: false };
  if (allView === "reset") {
    const resetActiveAllView = queryClient
      .getQueryCache()
      .findAll({ queryKey: localizationQueryKeys.languageKeys.infinitePrefix })
      .some((query) => query.isActive());
    void queryClient.resetQueries({ queryKey: localizationQueryKeys.languageKeys.infinitePrefix });
    return { resetActiveAllView };
  }

  const requestedIds = isRowRemoval(allView) ? allView.removedItemIds : null;
  const resetQueryKeys: QueryKey[] = [];
  let resetActiveAllView = false;
  const queries = queryClient.getQueriesData<InfiniteData<IBlocksLanguageKeyResponse>>({
    queryKey: localizationQueryKeys.languageKeys.infinitePrefix,
  });
  for (const [queryKey, data] of queries) {
    if (!data) continue;
    let removed = 0;
    const pages = data.pages.map((page) => {
      const keys = allView(page.keys);
      removed += page.keys.length - keys.length;
      return { ...page, keys };
    });
    const isActive =
      queryClient.getQueryCache().find({ queryKey, exact: true })?.isActive() ?? false;
    const emptied = removed > 0 && pages.every((page) => page.keys.length === 0);
    const isPagedByNumber = localizationQueryKeys.languageKeys.isPageNumberInfinite(queryKey);
    const mustReset =
      emptied ||
      (requestedIds !== null &&
        ((isPagedByNumber && (removed > 0 || isActive)) ||
          (isActive && removed < requestedIds.size)));
    if (mustReset) {
      resetQueryKeys.push(queryKey);
      resetActiveAllView ||= isActive;
      continue;
    }
    queryClient.setQueryData<InfiniteData<IBlocksLanguageKeyResponse>>(
      queryKey,
      removed === 0
        ? { ...data, pages }
        : {
            ...data,
            pages: pages.map((page) => ({
              ...page,
              totalCount: page.totalCount === null ? null : Math.max(page.totalCount - removed, 0),
            })),
          },
    );
  }
  for (const queryKey of resetQueryKeys) {
    void queryClient.resetQueries({ queryKey, exact: true });
  }
  return { resetActiveAllView };
};

/**
 * Replaces loaded rows with saved versions (matched by itemId). A save payload carries no
 * lastUpdateDate, so the row is stamped as updated now, as the server does on save.
 */
export const replaceLanguageKeyRows =
  (saved: Array<Partial<IBlocksLanguageKey> & { itemId: string }>): LanguageKeyRowsPatch =>
  (keys) => {
    const savedById = new Map(saved.map((key) => [key.itemId, key]));
    const now = new Date().toISOString();
    return keys.map((key) => {
      const update = savedById.get(key.itemId);
      return update ? { ...key, ...update, lastUpdateDate: update.lastUpdateDate ?? now } : key;
    });
  };

/**
 * How a key save refreshes the All view: a refused save changed nothing, a new key needs its
 * sorted position so the view reloads, and edited keys are swapped in place.
 */
export const allViewRefreshAfterSave = (
  response: { success?: boolean } | undefined,
  hasNewKey: boolean,
  savedKeys: Parameters<typeof replaceLanguageKeyRows>[0],
): AllViewRefresh => {
  if (response?.success === false) return "keep";
  if (hasNewKey) return "reset";
  return replaceLanguageKeyRows(savedKeys);
};

/**
 * The row a save payload stands for. A glossary-only save leaves the stored resources, routes and
 * context alone, so only its glossaryIds are patched in.
 */
export const savedLanguageKeyRow = ({
  isNewKey: _isNewKey,
  glossaryIdsOnly,
  ...key
}: ISaveBlocksLanguageKeyPayload): Partial<IBlocksLanguageKey> & { itemId: string } =>
  glossaryIdsOnly ? { itemId: key.itemId, glossaryIds: key.glossaryIds } : key;

export const removeLanguageKeyRows = (itemIds: string[]): LanguageKeyRowsRemoval => {
  const removedItemIds: ReadonlySet<string> = new Set(itemIds);
  return Object.assign(
    (keys: IBlocksLanguageKey[]) => keys.filter((key) => !removedItemIds.has(key.itemId)),
    { removedItemIds },
  );
};

export const removeGlossaryFromLanguageKeyRows =
  (glossaryId: string): LanguageKeyRowsPatch =>
  (keys) =>
    keys.map((key) => {
      const tagged = key.glossaryIds?.includes(glossaryId);
      const violated = key.glossaryViolations?.some((v) => v.glossaryId === glossaryId);
      if (!tagged && !violated) return key;
      return {
        ...key,
        ...(tagged && { glossaryIds: key.glossaryIds?.filter((id) => id !== glossaryId) }),
        ...(violated && {
          glossaryViolations: key.glossaryViolations?.filter((v) => v.glossaryId !== glossaryId),
        }),
      };
    });

/** When the worker's re-check after a glossary write has likely finished, in ms after the write. */
export const GLOSSARY_RECHECK_REFRESH_DELAYS_MS = [4_000, 15_000, 60_000] as const;

/**
 * Refreshes what shows glossary issues after a glossary is saved or deleted: key lists, key
 * details and glossary usage counts. The server re-checks keys later in a worker, so this runs
 * now and again after each delay. An All view on screen is kept (no jump, no chunk refetch);
 * one that is not is dropped so it loads fresh when opened.
 */
export const refreshKeysAfterGlossaryChange = (queryClient: QueryClient) => {
  const refresh = () => {
    refreshLanguageKeyLists(queryClient, "keep");
    queryClient.removeQueries({
      queryKey: localizationQueryKeys.languageKeys.infinitePrefix,
      type: "inactive",
    });
    void queryClient.invalidateQueries({ queryKey: localizationQueryKeys.languageKeys.detailPrefix });
    void queryClient.invalidateQueries({ queryKey: localizationQueryKeys.glossaries.all });
  };
  refresh();
  GLOSSARY_RECHECK_REFRESH_DELAYS_MS.forEach((delay) => setTimeout(refresh, delay));
};
