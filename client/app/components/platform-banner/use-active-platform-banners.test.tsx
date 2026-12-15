import { QueryClient, QueryClientProvider, focusManager } from "@tanstack/react-query";
import { act, renderHook } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const store = vi.hoisted(() => ({
  auth: { isAuthenticated: true },
  impersonate: {
    isImpersonated: false,
    impersonatedTenantId: null as string | null,
    originalTenantId: null as string | null,
  },
}));
vi.mock("@seliseblocks/genesis-os/store", () => ({
  useAuthStore: (selector: (state: { isAuthenticated: boolean }) => unknown) =>
    selector(store.auth),
  useImpersonateStore: Object.assign(() => store.impersonate, {
    getState: () => store.impersonate,
  }),
}));

const getActive = vi.hoisted(() => vi.fn());
vi.mock("@/components/platform-banner/platform-banner.service", () => ({
  getActivePlatformBanners: getActive,
}));

import { tenantScopedQueryKeyHashFn } from "@/lib/query/tenant-query-scope";
import { TenantCacheBoundary } from "@/providers/tenant-cache-boundary";
import {
  ACTIVE_PLATFORM_BANNERS_KEY,
  useActivePlatformBanners,
} from "@/components/platform-banner/use-active-platform-banners";

const SECOND = 1_000;
const MINUTE = 60 * SECOND;

const banner = (id: string, version = 1) => ({
  id,
  version,
  type: "Info" as const,
  message: `Banner ${id}`,
  isClosable: true,
  details: null,
});

/** The app's QueryClient defaults (query-provider.tsx). */
const appQueryClient = () =>
  new QueryClient({
    defaultOptions: {
      queries: {
        staleTime: MINUTE,
        retry: 1,
        refetchOnWindowFocus: false,
        queryKeyHashFn: tenantScopedQueryKeyHashFn,
      },
    },
  });

const setup = (queryClient = appQueryClient()) => {
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={queryClient}>
      <TenantCacheBoundary />
      {children}
    </QueryClientProvider>
  );
  return { queryClient, ...renderHook(() => useActivePlatformBanners(), { wrapper }) };
};

const advance = (ms: number) =>
  act(async () => {
    await vi.advanceTimersByTimeAsync(ms);
  });

let visibility: DocumentVisibilityState = "visible";

const setVisibility = async (state: DocumentVisibilityState) => {
  visibility = state;
  await act(async () => {
    document.dispatchEvent(new Event("visibilitychange", { bubbles: true }));
    await vi.advanceTimersByTimeAsync(0);
  });
};

describe("useActivePlatformBanners", () => {
  beforeEach(() => {
    vi.useFakeTimers();
    visibility = "visible";
    vi.spyOn(document, "visibilityState", "get").mockImplementation(() => visibility);
    focusManager.setFocused(undefined);
    store.auth.isAuthenticated = true;
    store.impersonate.isImpersonated = false;
    store.impersonate.impersonatedTenantId = null;
    store.impersonate.originalTenantId = "console-tenant";
    getActive.mockReset();
    getActive.mockResolvedValue([banner("a1")]);
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  it("sends no request while signed out (C1)", async () => {
    store.auth.isAuthenticated = false;
    const { result } = setup();
    await advance(10 * MINUTE);

    expect(getActive).not.toHaveBeenCalled();
    expect(result.current.data).toBeUndefined();
  });

  it("asks once on load, with the query's abort signal (H1)", async () => {
    const { result } = setup();
    await advance(0);

    expect(getActive).toHaveBeenCalledTimes(1);
    expect(getActive.mock.calls[0][0]).toBeInstanceOf(AbortSignal);
    expect(result.current.data).toEqual([banner("a1")]);
    expect(ACTIVE_PLATFORM_BANNERS_KEY).toEqual(["platform-banners", "active", "blocks-os"]);
  });

  it("refreshes on focus at most once a minute (H7, C4)", async () => {
    setup();
    await advance(0);

    await advance(30 * SECOND);
    await setVisibility("hidden");
    await setVisibility("visible");
    expect(getActive).toHaveBeenCalledTimes(1);

    await advance(31 * SECOND);
    await setVisibility("hidden");
    await setVisibility("visible");
    expect(getActive).toHaveBeenCalledTimes(2);

    await setVisibility("hidden");
    await setVisibility("visible");
    expect(getActive).toHaveBeenCalledTimes(2);
  });

  it("refreshes every 5 minutes while visible (H8)", async () => {
    setup();
    await advance(0);

    await advance(5 * MINUTE - SECOND);
    expect(getActive).toHaveBeenCalledTimes(1);
    await advance(SECOND);
    expect(getActive).toHaveBeenCalledTimes(2);
    await advance(5 * MINUTE);
    expect(getActive).toHaveBeenCalledTimes(3);
  });

  it("sends nothing while hidden, and one request when the tab shows again (C4, E7)", async () => {
    setup();
    await advance(0);
    await setVisibility("hidden");

    await advance(20 * MINUTE);
    expect(getActive).toHaveBeenCalledTimes(1);

    await setVisibility("visible");
    expect(getActive).toHaveBeenCalledTimes(2);
  });

  it("keeps the last banners after a failure, does not retry at once, and tries again later (C2, E6)", async () => {
    const { result } = setup();
    await advance(0);
    getActive.mockRejectedValue(new Error("network"));

    await advance(5 * MINUTE);
    expect(getActive).toHaveBeenCalledTimes(2);
    expect(result.current.data).toEqual([banner("a1")]);

    await advance(MINUTE);
    expect(getActive).toHaveBeenCalledTimes(2);

    getActive.mockResolvedValue([banner("a1", 2)]);
    await advance(4 * MINUTE);
    await advance(1);
    expect(getActive).toHaveBeenCalledTimes(3);
    expect(result.current.data).toEqual([banner("a1", 2)]);
  });

  it("counts a failure toward the once-a-minute focus limit (C4)", async () => {
    getActive.mockRejectedValue(new Error("network"));
    const { result } = setup();
    await advance(0);
    expect(result.current.isError).toBe(true);

    await setVisibility("hidden");
    await setVisibility("visible");
    expect(getActive).toHaveBeenCalledTimes(1);

    await advance(MINUTE);
    await setVisibility("hidden");
    await setVisibility("visible");
    expect(getActive).toHaveBeenCalledTimes(2);
  });

  it("is one entry for every tenant: a project switch neither refetches nor cancels it (H12)", async () => {
    store.impersonate.originalTenantId = null;
    let resolveFirst: (value: unknown) => void = () => undefined;
    getActive.mockImplementationOnce(() => new Promise((resolve) => (resolveFirst = resolve)));
    const { queryClient, rerender, result } = setup();
    await advance(0);
    const cancel = vi.spyOn(queryClient, "cancelQueries");

    // The first tenant change after a page load happens while the first request is still in flight.
    store.impersonate.originalTenantId = "console-tenant";
    rerender();
    await advance(0);
    resolveFirst([banner("a1")]);
    await advance(0);

    expect(cancel).toHaveBeenCalled();
    expect(result.current.data).toEqual([banner("a1")]);

    store.impersonate.isImpersonated = true;
    store.impersonate.impersonatedTenantId = "tenant-b";
    rerender();
    await advance(SECOND);

    expect(getActive).toHaveBeenCalledTimes(1);
    expect(result.current.data).toEqual([banner("a1")]);
    expect(queryClient.getQueryCache().findAll({ queryKey: ["platform-banners"] })).toHaveLength(1);
  });
});
