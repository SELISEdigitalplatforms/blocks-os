import "@/modules/localization/i18n";
import { InfiniteQueryObserver, QueryClient, QueryObserver } from "@tanstack/react-query";
import { afterEach, describe, expect, it, vi } from "vitest";

import { localizationQueryKeys } from "../constants/query-keys";
import {
  allViewRefreshAfterSave,
  GLOSSARY_RECHECK_REFRESH_DELAYS_MS,
  refreshKeysAfterGlossaryChange,
  refreshLanguageKeyLists,
  removeGlossaryFromLanguageKeyRows,
  removeLanguageKeyRows,
  replaceLanguageKeyRows,
  savedLanguageKeyRow,
} from "./language-key-list-cache";

const pagedKey = localizationQueryKeys.languageKeys.list(
  "t1",
  0,
  10,
  "",
  [],
  false,
  "KeyName",
  false,
  "",
  "",
  "",
  "",
  [],
  [],
);
const allViewKey = localizationQueryKeys.languageKeys.infinite("t1", {
  searchKey: "",
  moduleIds: [],
  sortProperty: "KeyName",
  isDescending: false,
  createStartDate: "",
  createEndDate: "",
  lastUpdateStartDate: "",
  lastUpdateEndDate: "",
  resourceSearchFilters: [],
  missingLanguages: [],
});

const seed = () => {
  const queryClient = new QueryClient({ defaultOptions: { queries: { gcTime: Infinity } } });
  queryClient.setQueryData(pagedKey, { totalCount: 2, keys: [] });
  queryClient.setQueryData(allViewKey, {
    pages: [
      { totalCount: 4, keys: [{ itemId: "a" }, { itemId: "b" }], hasMore: true, nextCursor: "c" },
      { totalCount: 4, keys: [{ itemId: "c" }, { itemId: "d" }], hasMore: false, nextCursor: null },
    ],
    pageParams: [null, "c"],
  });
  return queryClient;
};

type AllViewData = {
  pages: Array<{ totalCount: number; keys: Array<{ itemId: string; keyName?: string }> }>;
};

describe("refreshLanguageKeyLists", () => {
  it("invalidates paged lists but never the All view", () => {
    const queryClient = seed();
    refreshLanguageKeyLists(queryClient, "keep");

    expect(queryClient.getQueryState(pagedKey)?.isInvalidated).toBe(true);
    expect(queryClient.getQueryState(allViewKey)?.isInvalidated).toBe(false);
    expect(queryClient.getQueryData(allViewKey)).toBeDefined();
  });

  it("removes deleted rows from every loaded chunk and lowers the total on each", () => {
    const queryClient = seed();
    refreshLanguageKeyLists(queryClient, removeLanguageKeyRows(["b", "c"]));

    const data = queryClient.getQueryData<AllViewData>(allViewKey)!;
    expect(data.pages.flatMap((page) => page.keys.map((key) => key.itemId))).toEqual(["a", "d"]);
    expect(data.pages.map((page) => page.totalCount)).toEqual([2, 2]);
  });

  it("reloads the All view from its first chunk when every loaded row was removed", () => {
    const queryClient = seed();
    refreshLanguageKeyLists(queryClient, removeLanguageKeyRows(["a", "b", "c", "d"]));

    expect(queryClient.getQueryData(allViewKey)).toBeUndefined();
  });

  it("keeps an already empty All view when nothing was removed", () => {
    const queryClient = seed();
    const empty = { pages: [{ totalCount: 0, keys: [] }], pageParams: [null] };
    queryClient.setQueryData(allViewKey, empty);
    refreshLanguageKeyLists(queryClient, removeLanguageKeyRows(["a"]));

    expect(queryClient.getQueryData(allViewKey)).toEqual(empty);
  });

  it("replaces an edited row in place and keeps the total", () => {
    const queryClient = seed();
    refreshLanguageKeyLists(
      queryClient,
      replaceLanguageKeyRows([{ itemId: "c", keyName: "renamed" }]),
    );

    const data = queryClient.getQueryData<AllViewData>(allViewKey)!;
    expect(data.pages[1].keys[0]).toMatchObject({ itemId: "c", keyName: "renamed" });
    expect(data.pages.map((page) => page.totalCount)).toEqual([4, 4]);
  });

  it("resets the All view to reload from its first chunk", () => {
    const queryClient = seed();
    refreshLanguageKeyLists(queryClient, "reset");

    expect(queryClient.getQueryData(allViewKey)).toBeUndefined();
  });
});

describe("refreshLanguageKeyLists after a delete", () => {
  const duplicatesKey = localizationQueryKeys.languageKeys.infinite("t1", {
    searchKey: "",
    moduleIds: [],
    sortProperty: "KeyName",
    isDescending: false,
    createStartDate: "",
    createEndDate: "",
    lastUpdateStartDate: "",
    lastUpdateEndDate: "",
    resourceSearchFilters: [],
    missingLanguages: [],
    onlyDuplicates: true,
  });

  const seedDuplicates = (queryClient: QueryClient) =>
    queryClient.setQueryData(duplicatesKey, {
      pages: [
        { totalCount: 250, keys: [{ itemId: "a1" }, { itemId: "a2" }], hasMore: false },
        { totalCount: 250, keys: [{ itemId: "b1" }, { itemId: "b2" }], hasMore: false },
      ],
      pageParams: [null, 1],
    });

  /** Puts a query on screen, as the table does; `queryFn` counts the chunk requests. */
  const observe = (queryClient: QueryClient, queryKey: readonly unknown[]) => {
    const queryFn = vi.fn(() => new Promise<never>(() => {}));
    const observer = new InfiniteQueryObserver(queryClient, {
      queryKey,
      queryFn,
      initialPageParam: null,
      getNextPageParam: () => undefined,
      staleTime: Infinity,
    });
    const unsubscribe = observer.subscribe(() => {});
    return { queryFn, unsubscribe };
  };

  it("reloads an on-screen duplicates list from its first chunk once, after rows were deleted", () => {
    const queryClient = seed();
    seedDuplicates(queryClient);
    const { queryFn, unsubscribe } = observe(queryClient, duplicatesKey);

    const result = refreshLanguageKeyLists(queryClient, removeLanguageKeyRows(["a1"]));

    expect(result).toEqual({ resetActiveAllView: true });
    expect(queryClient.getQueryData(duplicatesKey)).toBeUndefined();
    expect(queryFn).toHaveBeenCalledTimes(1);
    expect(queryFn).toHaveBeenCalledWith(expect.objectContaining({ pageParam: null }));
    unsubscribe();
  });

  it("reloads an on-screen duplicates list even when none of its loaded rows were deleted", () => {
    const queryClient = seed();
    seedDuplicates(queryClient);
    const { queryFn, unsubscribe } = observe(queryClient, duplicatesKey);

    const result = refreshLanguageKeyLists(queryClient, removeLanguageKeyRows(["evicted"]));

    expect(result.resetActiveAllView).toBe(true);
    expect(queryClient.getQueryData(duplicatesKey)).toBeUndefined();
    expect(queryFn).toHaveBeenCalledTimes(1);
    unsubscribe();
  });

  it("drops an off-screen duplicates list that held deleted rows, without a request", () => {
    const queryClient = seed();
    seedDuplicates(queryClient);
    const fetch = vi.spyOn(queryClient, "fetchQuery");

    const result = refreshLanguageKeyLists(queryClient, removeLanguageKeyRows(["b2"]));

    expect(result.resetActiveAllView).toBe(false);
    expect(queryClient.getQueryData(duplicatesKey)).toBeUndefined();
    expect(queryClient.getQueryState(duplicatesKey)?.fetchStatus).toBe("idle");
    expect(fetch).not.toHaveBeenCalled();
  });

  it("keeps an off-screen duplicates list that held none of the deleted rows", () => {
    const queryClient = seed();
    seedDuplicates(queryClient);
    const before = queryClient.getQueryData(duplicatesKey);

    refreshLanguageKeyLists(queryClient, removeLanguageKeyRows(["zzz"]));

    expect(queryClient.getQueryData(duplicatesKey)).toEqual(before);
  });

  it("reloads the on-screen cursor list when some deleted keys were no longer loaded", () => {
    const queryClient = seed();
    const { queryFn, unsubscribe } = observe(queryClient, allViewKey);

    // "x" sat in a chunk that was evicted while scrolling, so the loaded rows can't say the total.
    const result = refreshLanguageKeyLists(queryClient, removeLanguageKeyRows(["a", "x"]));

    expect(result.resetActiveAllView).toBe(true);
    expect(queryClient.getQueryData(allViewKey)).toBeUndefined();
    expect(queryFn).toHaveBeenCalledTimes(1);
    unsubscribe();
  });

  it("patches the on-screen cursor list in place, with no request, when every deleted key was loaded", () => {
    const queryClient = seed();
    const { queryFn, unsubscribe } = observe(queryClient, allViewKey);

    const result = refreshLanguageKeyLists(queryClient, removeLanguageKeyRows(["b", "c"]));

    expect(result.resetActiveAllView).toBe(false);
    const data = queryClient.getQueryData<AllViewData>(allViewKey)!;
    expect(data.pages.flatMap((page) => page.keys.map((key) => key.itemId))).toEqual(["a", "d"]);
    expect(data.pages.map((page) => page.totalCount)).toEqual([2, 2]);
    expect(queryFn).not.toHaveBeenCalled();
    unsubscribe();
  });

  it("reports an on-screen cursor list emptied by the delete as reset", () => {
    const queryClient = seed();
    const { queryFn, unsubscribe } = observe(queryClient, allViewKey);

    const result = refreshLanguageKeyLists(queryClient, removeLanguageKeyRows(["a", "b", "c", "d"]));

    expect(result.resetActiveAllView).toBe(true);
    expect(queryFn).toHaveBeenCalledTimes(1);
    unsubscribe();
  });

  it("patches an off-screen cursor list in place even when some deleted keys were not loaded", () => {
    const queryClient = seed();

    const result = refreshLanguageKeyLists(queryClient, removeLanguageKeyRows(["a", "x", "y"]));

    expect(result.resetActiveAllView).toBe(false);
    const data = queryClient.getQueryData<AllViewData>(allViewKey)!;
    expect(data.pages.flatMap((page) => page.keys.map((key) => key.itemId))).toEqual([
      "b",
      "c",
      "d",
    ]);
    expect(data.pages.map((page) => page.totalCount)).toEqual([3, 3]);
  });

  it("leaves an off-screen cursor list holding none of the deleted keys as it was", () => {
    const queryClient = seed();
    const before = queryClient.getQueryData<AllViewData>(allViewKey);

    refreshLanguageKeyLists(queryClient, removeLanguageKeyRows(["x"]));

    expect(queryClient.getQueryData(allViewKey)).toEqual(before);
  });

  it("keeps an unknown total unknown and never lowers a total below zero", () => {
    const queryClient = seed();
    queryClient.setQueryData(allViewKey, {
      pages: [
        { totalCount: null, keys: [{ itemId: "a" }, { itemId: "b" }, { itemId: "c" }] },
        { totalCount: 1, keys: [{ itemId: "d" }] },
      ],
      pageParams: [null, "d"],
    });

    refreshLanguageKeyLists(queryClient, removeLanguageKeyRows(["a", "b"]));

    const data = queryClient.getQueryData<{ pages: Array<{ totalCount: number | null }> }>(
      allViewKey,
    )!;
    expect(data.pages.map((page) => page.totalCount)).toEqual([null, 0]);
  });

  it("never resets for a patch that deletes nothing, even on screen", () => {
    const queryClient = seed();
    seedDuplicates(queryClient);
    const cursor = observe(queryClient, allViewKey);
    const duplicates = observe(queryClient, duplicatesKey);

    const result = refreshLanguageKeyLists(
      queryClient,
      replaceLanguageKeyRows([{ itemId: "a1", keyName: "renamed" }]),
    );

    expect(result.resetActiveAllView).toBe(false);
    expect(queryClient.getQueryData<AllViewData>(duplicatesKey)!.pages[0].keys[0]).toMatchObject({
      itemId: "a1",
      keyName: "renamed",
    });
    expect(
      queryClient.getQueryData<AllViewData>(duplicatesKey)!.pages.map((page) => page.totalCount),
    ).toEqual([250, 250]);
    expect(cursor.queryFn).not.toHaveBeenCalled();
    expect(duplicates.queryFn).not.toHaveBeenCalled();
    cursor.unsubscribe();
    duplicates.unsubscribe();
  });

  it("reports a reset of every All view as on screen only when one was", () => {
    const offScreen = seed();
    expect(refreshLanguageKeyLists(offScreen, "reset")).toEqual({ resetActiveAllView: false });

    const onScreen = seed();
    const { unsubscribe } = observe(onScreen, allViewKey);
    expect(refreshLanguageKeyLists(onScreen, "reset")).toEqual({ resetActiveAllView: true });
    unsubscribe();
  });

  it("reports nothing reset when the All view is kept", () => {
    const queryClient = seed();
    const { queryFn, unsubscribe } = observe(queryClient, allViewKey);
    expect(refreshLanguageKeyLists(queryClient, "keep")).toEqual({ resetActiveAllView: false });
    expect(queryFn).not.toHaveBeenCalled();
    unsubscribe();
  });
});

describe("removeLanguageKeyRows", () => {
  it("filters the deleted rows and carries every requested ID, loaded or not", () => {
    const patch = removeLanguageKeyRows(["a", "x", "a"]);
    expect(patch([{ itemId: "a" }, { itemId: "b" }] as never)).toEqual([{ itemId: "b" }]);
    expect([...patch.removedItemIds]).toEqual(["a", "x"]);
  });

  it("is the only patch that carries deleted IDs", () => {
    expect(replaceLanguageKeyRows([])).not.toHaveProperty("removedItemIds");
    expect(removeGlossaryFromLanguageKeyRows("g1")).not.toHaveProperty("removedItemIds");
  });
});

describe("allViewRefreshAfterSave", () => {
  const saved = [{ itemId: "c", keyName: "renamed" }];

  it("keeps the rows when the server refused the save, even for a new key", () => {
    expect(allViewRefreshAfterSave({ success: false }, true, saved)).toBe("keep");
  });

  it("reloads when the save added a key", () => {
    expect(allViewRefreshAfterSave({ success: true }, true, saved)).toBe("reset");
  });

  it.each([{ success: true }, undefined])(
    "patches the saved rows in place (response %o)",
    (response) => {
      const patch = allViewRefreshAfterSave(response, false, saved);
      expect(typeof patch).toBe("function");
      expect((patch as (keys: { itemId: string }[]) => unknown)([{ itemId: "c" }])).toEqual([
        expect.objectContaining({ itemId: "c", keyName: "renamed" }),
      ]);
    },
  );
});

describe("refreshKeysAfterGlossaryChange", () => {
  afterEach(() => {
    vi.useRealTimers();
  });

  it("refreshes now and again after the worker's re-check is likely done", () => {
    vi.useFakeTimers();
    const queryClient = seed();
    const invalidate = vi.spyOn(queryClient, "invalidateQueries");
    refreshKeysAfterGlossaryChange(queryClient);
    const callsNow = invalidate.mock.calls.length;
    expect(callsNow).toBeGreaterThan(0);
    expect(queryClient.getQueryState(pagedKey)?.isInvalidated).toBe(true);

    vi.advanceTimersByTime(GLOSSARY_RECHECK_REFRESH_DELAYS_MS[0]);
    expect(invalidate.mock.calls.length).toBe(callsNow * 2);
    vi.advanceTimersByTime(GLOSSARY_RECHECK_REFRESH_DELAYS_MS[1] - GLOSSARY_RECHECK_REFRESH_DELAYS_MS[0]);
    expect(invalidate.mock.calls.length).toBe(callsNow * 3);
    vi.advanceTimersByTime(GLOSSARY_RECHECK_REFRESH_DELAYS_MS[2] - GLOSSARY_RECHECK_REFRESH_DELAYS_MS[1]);
    expect(invalidate.mock.calls.length).toBe(callsNow * 4);
  });

  it("refreshes at 4 s, 15 s and 60 s", () => {
    expect(GLOSSARY_RECHECK_REFRESH_DELAYS_MS).toEqual([4_000, 15_000, 60_000]);
  });

  it("drops an All view that is not on screen and never refetches one that is", () => {
    const queryClient = seed();
    refreshKeysAfterGlossaryChange(queryClient);
    // No observer in this test, so the All view is inactive and is dropped.
    expect(queryClient.getQueryData(allViewKey)).toBeUndefined();

    const mounted = seed();
    const observer = new QueryObserver(mounted, {
      queryKey: allViewKey,
      queryFn: () => new Promise<never>(() => {}),
      staleTime: Infinity,
    });
    const unsubscribe = observer.subscribe(() => {});
    refreshKeysAfterGlossaryChange(mounted);
    expect(mounted.getQueryData(allViewKey)).toBeDefined();
    expect(mounted.getQueryState(allViewKey)?.isInvalidated).toBe(false);
    unsubscribe();
  });
});

describe("savedLanguageKeyRow", () => {
  const payload = {
    itemId: "k1",
    keyName: "open",
    moduleId: "m1",
    resources: [{ culture: "de-DE", value: "Stale" }],
    routes: ["/old"],
    glossaryIds: ["g1"],
    isPartiallyTranslated: false,
    context: "Stale context",
  };

  it("patches only the glossary ids of a glossary-only save", () => {
    expect(savedLanguageKeyRow({ ...payload, glossaryIdsOnly: true })).toEqual({
      itemId: "k1",
      glossaryIds: ["g1"],
    });
  });

  it("patches the whole saved key otherwise, without the request-only flags", () => {
    const { itemId, keyName, resources, context } = savedLanguageKeyRow({
      ...payload,
      isNewKey: false,
    }) as typeof payload & { isNewKey?: boolean };
    expect({ itemId, keyName, resources, context }).toEqual({
      itemId: "k1",
      keyName: "open",
      resources: payload.resources,
      context: "Stale context",
    });
    expect(savedLanguageKeyRow({ ...payload, isNewKey: true })).not.toHaveProperty("isNewKey");
  });
});

describe("removeGlossaryFromLanguageKeyRows", () => {
  it("drops the glossary's tag and violations and leaves other rows as they are", () => {
    const untouched = { itemId: "b", glossaryIds: ["g2"] };
    const rows = removeGlossaryFromLanguageKeyRows("g1")([
      {
        itemId: "a",
        glossaryIds: ["g1", "g2"],
        glossaryViolations: [{ glossaryId: "g1" }, { glossaryId: "g2" }],
      },
      untouched,
    ] as never);
    expect(rows[0]).toEqual({
      itemId: "a",
      glossaryIds: ["g2"],
      glossaryViolations: [{ glossaryId: "g2" }],
    });
    expect(rows[1]).toBe(untouched);
  });
});
