import { useQuery, type Query } from "@tanstack/react-query";
import { useAuthStore } from "@seliseblocks/genesis-os/store";
import { SERVICE_NAME } from "@/constants/service.constant";
import { getActivePlatformBanners } from "@/components/platform-banner/platform-banner.service";
import type { IPlatformBanner } from "@/components/platform-banner/platform-banner.types";

/**
 * Banners are the same for every tenant: "platform-banners" is a tenant-agnostic key prefix
 * (`TENANT_AGNOSTIC_KEY_PREFIXES`), so a project switch neither refetches nor cancels this query.
 */
export const ACTIVE_PLATFORM_BANNERS_KEY = ["platform-banners", "active", SERVICE_NAME] as const;

export const BANNERS_STALE_MS = 60_000;
export const BANNERS_REFRESH_MS = 5 * 60_000;

/**
 * A focus refresh only when the last request, answered or failed, is at least a minute old. `staleTime` alone
 * would let every focus after a failure send another request.
 */
export const shouldRefetchBannersOnFocus = (query: Query<IPlatformBanner[]>) =>
  Date.now() - Math.max(query.state.dataUpdatedAt, query.state.errorUpdatedAt) >= BANNERS_STALE_MS;

/**
 * The live Blocks OS banners for the signed-in user: on load, on focus (at most once a minute) and every 5 minutes
 * while the tab is visible. Failures are never shown and never retried at once; the query keeps its last good data.
 */
export function useActivePlatformBanners() {
  const isAuthenticated = useAuthStore((state) => state.isAuthenticated);
  return useQuery({
    queryKey: ACTIVE_PLATFORM_BANNERS_KEY,
    queryFn: ({ signal }) => getActivePlatformBanners(signal),
    enabled: isAuthenticated,
    staleTime: BANNERS_STALE_MS,
    refetchOnWindowFocus: shouldRefetchBannersOnFocus,
    refetchOnReconnect: false,
    refetchInterval: BANNERS_REFRESH_MS,
    refetchIntervalInBackground: false,
    retry: false,
  });
}
