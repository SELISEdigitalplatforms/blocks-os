import { useMemo } from "react";
import { useQueryClient, type InfiniteData } from "@tanstack/react-query";
import { useProjectStore } from "@seliseblocks/genesis-os";
import { localizationQueryKeys } from "@/modules/localization/constants/query-keys";
import type { IBlocksLanguageKeyResponse } from "@/modules/localization/models/language";
import { languageManagerService } from "@/modules/localization/services/language-manager.service";
import type { useKeysFilterQueryParams } from "@/modules/localization/components/language-table-toolbar/language-table-toolbar";
import {
  buildKeyListFilter,
  useGetBlocksLanguageKey,
  useGetBlocksLanguageKeysInfinite,
  useGetGlossaryIssueCount,
} from "@/modules/localization/hooks/use-language-manager";
import {
  ALL_KEYS_PAGE_SIZE,
  DEFAULT_KEY_PAGE_SIZE,
  getInclusiveDateRange,
} from "../language-table.utils";

interface UseLanguageKeysQueriesOptions {
  queryParams: ReturnType<typeof useKeysFilterQueryParams>["queryParams"];
  sortQueryParams: { property: string; isDescending: boolean };
  resourceSearchFilters: { culture: string; searchText: string }[];
}

/**
 * The keys table reads from one of two queries: numbered pages, or the chunked All view. Both are
 * declared (only the active one is enabled) and this returns the active view's rows and state.
 */
export const useLanguageKeysQueries = ({
  queryParams,
  sortQueryParams,
  resourceSearchFilters,
}: UseLanguageKeysQueriesOptions) => {
  const tenantId = useProjectStore()?.selectedProject?.tenantId || "";
  const queryClient = useQueryClient();
  // "all" is the virtualized All view (chunked, cursor-based); a number is a regular page size.
  const isAllView = queryParams.pageSize === ALL_KEYS_PAGE_SIZE;
  const pagedPageSize =
    queryParams.pageSize === ALL_KEYS_PAGE_SIZE
      ? DEFAULT_KEY_PAGE_SIZE
      : (queryParams.pageSize ?? DEFAULT_KEY_PAGE_SIZE);
  const createDateRange = getInclusiveDateRange(
    queryParams.createStartDate,
    queryParams.createEndDate,
  );
  const lastUpdateDateRange = getInclusiveDateRange(
    queryParams.lastUpdateStartDate,
    queryParams.lastUpdateEndDate,
  );
  const activeResourceSearchFilters =
    resourceSearchFilters.length > 0 ? resourceSearchFilters : undefined;

  const pagedKeysQuery = useGetBlocksLanguageKey(
    queryParams.pageNumber ?? 0,
    pagedPageSize,
    queryParams.search ?? "",
    queryParams.moduleIds ?? [],
    false,
    sortQueryParams.property,
    sortQueryParams.isDescending,
    createDateRange,
    lastUpdateDateRange,
    activeResourceSearchFilters,
    queryParams.missingLanguages ?? [],
    !isAllView,
    queryParams.duplicates,
    queryParams.glossaryIssues,
  );
  const allViewFilterOptions = {
    searchKey: queryParams.search ?? "",
    moduleIds: queryParams.moduleIds ?? [],
    sortProperty: sortQueryParams.property,
    isDescending: sortQueryParams.isDescending,
    createDateRange,
    lastUpdateDateRange,
    resourceSearchFilters: activeResourceSearchFilters,
    missingLanguages: queryParams.missingLanguages ?? [],
    onlyDuplicates: queryParams.duplicates,
    hasGlossaryViolations: queryParams.glossaryIssues,
  };
  const allViewQuery = useGetBlocksLanguageKeysInfinite({
    ...allViewFilterOptions,
    enabled: isAllView,
  });
  const glossaryIssueCountQuery = useGetGlossaryIssueCount({
    searchKey: queryParams.search ?? "",
    moduleIds: queryParams.moduleIds ?? [],
    createStartDate: createDateRange?.startDate ?? "",
    createEndDate: createDateRange?.endDate ?? "",
    lastUpdateStartDate: lastUpdateDateRange?.startDate ?? "",
    lastUpdateEndDate: lastUpdateDateRange?.endDate ?? "",
    resourceSearchFilters: resourceSearchFilters,
    missingLanguages: queryParams.missingLanguages ?? [],
    onlyDuplicates: queryParams.duplicates,
  });
  const allViewKeys = useMemo(
    () => allViewQuery.data?.pages.flatMap((page) => page.keys) ?? [],
    [allViewQuery.data],
  );
  // Every chunk carries the total forward, so the newest one is current even after eviction.
  const allViewTotalCount = allViewQuery.data?.pages.at(-1)?.totalCount ?? 0;
  const pagedData = pagedKeysQuery.data;

  // Same key as useGetBlocksLanguageKeysInfinite builds for these filters.
  const allViewQueryKey = localizationQueryKeys.languageKeys.infinite(tenantId, {
    searchKey: allViewFilterOptions.searchKey,
    moduleIds: allViewFilterOptions.moduleIds,
    sortProperty: allViewFilterOptions.sortProperty,
    isDescending: allViewFilterOptions.isDescending,
    createStartDate: createDateRange?.startDate ?? "",
    createEndDate: createDateRange?.endDate ?? "",
    lastUpdateStartDate: lastUpdateDateRange?.startDate ?? "",
    lastUpdateEndDate: lastUpdateDateRange?.endDate ?? "",
    resourceSearchFilters: activeResourceSearchFilters ?? [],
    missingLanguages: allViewFilterOptions.missingLanguages,
    onlyDuplicates: allViewFilterOptions.onlyDuplicates ?? false,
    hasGlossaryViolations: allViewFilterOptions.hasGlossaryViolations ?? false,
  });

  // The All view reloads from its first chunk (one request), never by refetching every loaded chunk.
  const refetchLanguageKeys = isAllView
    ? async () => {
        await queryClient.resetQueries({ queryKey: allViewQueryKey, exact: true });
        const firstChunk =
          queryClient.getQueryData<InfiniteData<IBlocksLanguageKeyResponse>>(allViewQueryKey)
            ?.pages[0];
        return { data: { totalCount: firstChunk?.totalCount ?? 0, keys: firstChunk?.keys } };
      }
    : pagedKeysQuery.refetch;

  /** The active filter's total, from one single-row request; no cache is written. */
  const probeTotalCount = async () => {
    const response = await languageManagerService.fetchBlocksLanguageKey({
      ...buildKeyListFilter(allViewFilterOptions),
      pageNumber: 0,
      pageSize: 1,
      includeTotalCount: true,
    });
    return response.totalCount ?? 0;
  };

  const isDuplicatesTruncated = isAllView
    ? allViewQuery.data?.pages.some((page) => page.duplicatesTruncated)
    : pagedData?.duplicatesTruncated;

  return {
    isAllView,
    pagedPageSize,
    createDateRange,
    lastUpdateDateRange,
    allViewQuery,
    allViewKeys,
    allViewTotalCount,
    /** What the All view's query filters by; an "all matching" bulk action sends it. */
    allViewFilter: buildKeyListFilter(allViewFilterOptions),
    pagedData,
    isLoading: isAllView ? allViewQuery.isLoading : pagedKeysQuery.isLoading,
    isFetching: isAllView ? allViewQuery.isFetching : pagedKeysQuery.isFetching,
    isPlaceholderData: isAllView ? false : pagedKeysQuery.isPlaceholderData,
    currentTotalCount: isAllView ? allViewTotalCount : (pagedData?.totalCount ?? 0),
    refetchLanguageKeys,
    probeTotalCount,
    showDuplicatesTruncatedNote: Boolean(queryParams.duplicates && isDuplicatesTruncated),
    glossaryIssueCount: glossaryIssueCountQuery.data,
  };
};
