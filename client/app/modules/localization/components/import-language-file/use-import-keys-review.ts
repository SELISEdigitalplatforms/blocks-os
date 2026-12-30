import { useEffect, useEffectEvent, useState } from "react";
import { useLanguageImportReviewKeys } from "@/modules/localization/hooks/use-language-manager";
import type {
  ILanguageImportReview,
  LanguageImportKeyStatus,
} from "@/modules/localization/models/language";
import { readImportKeysError } from "./import-keys-errors";

export const REVIEW_PAGE_SIZE = 50;
/** As under the glossary tables; the server allows up to 100. */
export const REVIEW_PAGE_SIZE_OPTIONS = [10, 20, 50];
export const REVIEW_SEARCH_MAX_LENGTH = 200;
export const REVIEW_SEARCH_DEBOUNCE_MS = 300;

export type ReviewStatusFilter = LanguageImportKeyStatus | "all";

/** The list opens on the riskiest rows: Changed, else New, else everything (SPEC21 D2). */
export const defaultStatusFilter = (review: ILanguageImportReview): ReviewStatusFilter => {
  if (review.summary.changedKeys > 0) return "changed";
  if (review.summary.newKeys > 0) return "new";
  return "all";
};

/**
 * The key list of one review: its filters, its page and the page request. Filters reset the page; the
 * search is trimmed and sent 300 ms after the last keystroke, and never when it is over 200 characters.
 * Only one page of rows is held at a time; the query key carries every filter, so the answer to an
 * older filter is never shown for a newer one. `onExpired` runs once when the server no longer has the
 * review.
 */
export const useImportKeysReview = (
  review: ILanguageImportReview | null,
  onExpired: () => void,
) => {
  const reviewId = review?.reviewId ?? null;
  const [statusFilter, setStatusFilter] = useState<ReviewStatusFilter>("all");
  const [moduleFilter, setModuleFilter] = useState<string | null>(null);
  const [searchText, setSearchText] = useState("");
  const [search, setSearch] = useState("");
  // 0-based, as the Localization Pagination counts.
  const [page, setPage] = useState(0);
  const [pageSize, setPageSize] = useState(REVIEW_PAGE_SIZE);
  const [filtersFor, setFiltersFor] = useState<string | null>(null);

  // A new review (first load, or a re-review after a 409) starts on its default filter and page 1.
  if (review && filtersFor !== review.reviewId) {
    setFiltersFor(review.reviewId);
    setStatusFilter(defaultStatusFilter(review));
    setModuleFilter(null);
    setSearchText("");
    setSearch("");
    setPage(0);
  }

  const searchTooLong = searchText.trim().length > REVIEW_SEARCH_MAX_LENGTH;

  useEffect(() => {
    const trimmed = searchText.trim();
    if (trimmed.length > REVIEW_SEARCH_MAX_LENGTH || trimmed === search) return;
    const timer = setTimeout(() => {
      setSearch(trimmed);
      setPage(0);
    }, REVIEW_SEARCH_DEBOUNCE_MS);
    return () => clearTimeout(timer);
  }, [searchText, search]);

  const query = useLanguageImportReviewKeys(
    {
      reviewId: reviewId ?? "",
      page: page + 1,
      pageSize,
      status: statusFilter === "all" ? null : statusFilter,
      moduleName: moduleFilter,
      search: search || null,
    },
    { enabled: !!reviewId && filtersFor === reviewId },
  );

  const expired =
    query.isError && readImportKeysError(query.error, "page")?.code === "REVIEW_NOT_FOUND";
  const notifyExpired = useEffectEvent(onExpired);
  useEffect(() => {
    if (expired) notifyExpired();
  }, [expired, reviewId]);

  const changeStatusFilter = (value: ReviewStatusFilter) => {
    setStatusFilter(value);
    setPage(0);
  };
  const changeModuleFilter = (value: string | null) => {
    setModuleFilter(value);
    setPage(0);
  };
  const changePageSize = (value: number) => {
    setPageSize(value);
    setPage(0);
  };

  return {
    statusFilter,
    setStatusFilter: changeStatusFilter,
    moduleFilter,
    setModuleFilter: changeModuleFilter,
    searchText,
    setSearchText,
    searchTooLong,
    page,
    setPage,
    pageSize,
    setPageSize: changePageSize,
    keys: query.data?.keys ?? [],
    totalCount: query.data?.totalCount ?? 0,
    isLoading: query.isPending && query.fetchStatus !== "idle",
    isFetching: query.isFetching,
    isError: query.isError && !expired,
    refetch: query.refetch,
  };
};
