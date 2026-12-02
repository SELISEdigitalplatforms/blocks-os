import { renderHook } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";

import { localizationQueryKeys } from "@/modules/localization/constants/query-keys";
import { languageManagerService } from "@/modules/localization/services/language-manager.service";
import { createQueryWrapper } from "@/modules/localization/test-utils/query-wrapper";
import { useLanguageKeysQueries } from "./use-language-keys-queries";

const pagedRefetch = vi.fn();

vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await vi.importActual<Record<string, unknown>>("@seliseblocks/genesis-os")),
  useProjectStore: () => ({ selectedProject: { tenantId: "t1" } }),
}));
vi.mock("@/modules/localization/services/language-manager.service", () => ({
  languageManagerService: { fetchBlocksLanguageKey: vi.fn() },
}));
vi.mock("@/modules/localization/hooks/use-language-manager", async () => ({
  ...(await vi.importActual<Record<string, unknown>>(
    "@/modules/localization/hooks/use-language-manager",
  )),
  useGetBlocksLanguageKey: () => ({ data: undefined, refetch: pagedRefetch }),
  useGetBlocksLanguageKeysInfinite: () => ({ data: undefined }),
  useGetGlossaryIssueCount: () => ({ data: undefined }),
}));

const sort = { property: "KeyName", isDescending: false };
const allViewParams = { pageSize: "all", search: "greet", moduleIds: ["m1"] } as never;

const allViewKey = localizationQueryKeys.languageKeys.infinite("t1", {
  searchKey: "greet",
  moduleIds: ["m1"],
  sortProperty: "KeyName",
  isDescending: false,
  createStartDate: "",
  createEndDate: "",
  lastUpdateStartDate: "",
  lastUpdateEndDate: "",
  resourceSearchFilters: [],
  missingLanguages: [],
  onlyDuplicates: false,
  hasGlossaryViolations: false,
});

describe("useLanguageKeysQueries", () => {
  beforeEach(() => vi.clearAllMocks());

  it("reloads the All view from its first chunk with one reset, not a refetch of every chunk", async () => {
    const { wrapper, queryClient } = createQueryWrapper();
    const reset = vi.spyOn(queryClient, "resetQueries").mockImplementation(async () => {
      queryClient.setQueryData(allViewKey, {
        pages: [{ totalCount: 7, keys: [{ itemId: "k1" }] }],
        pageParams: [null],
      });
    });
    const { result } = renderHook(
      () =>
        useLanguageKeysQueries({
          queryParams: allViewParams,
          sortQueryParams: sort,
          resourceSearchFilters: [],
        }),
      { wrapper },
    );

    expect(result.current.isAllView).toBe(true);
    await expect(result.current.refetchLanguageKeys()).resolves.toEqual({
      data: { totalCount: 7, keys: [{ itemId: "k1" }] },
    });
    expect(reset).toHaveBeenCalledExactlyOnceWith({ queryKey: allViewKey, exact: true });
    expect(pagedRefetch).not.toHaveBeenCalled();
  });

  it("reports a zero total when the All view has no first chunk after the reset", async () => {
    const { wrapper, queryClient } = createQueryWrapper();
    vi.spyOn(queryClient, "resetQueries").mockResolvedValue();
    const { result } = renderHook(
      () =>
        useLanguageKeysQueries({
          queryParams: allViewParams,
          sortQueryParams: sort,
          resourceSearchFilters: [],
        }),
      { wrapper },
    );

    await expect(result.current.refetchLanguageKeys()).resolves.toEqual({
      data: { totalCount: 0, keys: undefined },
    });
  });

  it("uses the paged query's refetch outside the All view", () => {
    const { wrapper } = createQueryWrapper();
    const { result } = renderHook(
      () =>
        useLanguageKeysQueries({
          queryParams: { pageSize: 10, pageNumber: 0 } as never,
          sortQueryParams: sort,
          resourceSearchFilters: [],
        }),
      { wrapper },
    );

    expect(result.current.isAllView).toBe(false);
    expect(result.current.refetchLanguageKeys).toBe(pagedRefetch);
  });

  it("probes the filtered total with a single one-row request", async () => {
    vi.mocked(languageManagerService.fetchBlocksLanguageKey).mockResolvedValue({
      totalCount: 42,
    } as never);
    const { wrapper } = createQueryWrapper();
    const { result } = renderHook(
      () =>
        useLanguageKeysQueries({
          queryParams: allViewParams,
          sortQueryParams: sort,
          resourceSearchFilters: [],
        }),
      { wrapper },
    );

    await expect(result.current.probeTotalCount()).resolves.toBe(42);
    expect(languageManagerService.fetchBlocksLanguageKey).toHaveBeenCalledExactlyOnceWith(
      expect.objectContaining({
        searchKey: "greet",
        moduleIds: ["m1"],
        pageNumber: 0,
        pageSize: 1,
        includeTotalCount: true,
      }),
    );
  });

  it("treats a probe response without a total as zero", async () => {
    vi.mocked(languageManagerService.fetchBlocksLanguageKey).mockResolvedValue({} as never);
    const { wrapper } = createQueryWrapper();
    const { result } = renderHook(
      () =>
        useLanguageKeysQueries({
          queryParams: allViewParams,
          sortQueryParams: sort,
          resourceSearchFilters: [],
        }),
      { wrapper },
    );

    await expect(result.current.probeTotalCount()).resolves.toBe(0);
  });
});
