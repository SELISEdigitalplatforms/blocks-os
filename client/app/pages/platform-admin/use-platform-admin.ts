import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useImpersonateStore } from "@seliseblocks/genesis-os/store";
import {
  IGetPlatformTenantsQuery,
  platformAdminService,
} from "@/pages/platform-admin/platform-admin.service";

const PLATFORM_ADMIN_KEY = ["identifier", "platform-admin"] as const;

/**
 * Whether the platform admin menu may show for the environment in the URL.
 *
 * The server only answers yes for a caller impersonated into the root tenant, so this asks once the
 * console has entered the environment, and asks again when it does. Keying on the impersonation
 * state matters for the root project in particular: its tenant is the same before and after
 * entering it, so the tenant-scoped cache would otherwise hand back the "no" fetched before entering.
 * Until then, and on any error, the answer is "no": the menu never flashes for a caller the server
 * would refuse, and the route guard waits instead of redirecting.
 */
export const usePlatformAdminAccess = (itemId?: string) => {
  const { isInitialized, isImpersonated, impersonationError } = useImpersonateStore();
  const ready = Boolean(itemId) && isInitialized && isImpersonated;

  const { data, isLoading } = useQuery({
    queryKey: [...PLATFORM_ADMIN_KEY, "access", itemId, isImpersonated],
    queryFn: () => platformAdminService.getAccess(),
    enabled: ready,
    retry: false,
    staleTime: 60 * 1000,
  });

  const granted = ready && data?.isPlatformAdmin === true;
  return {
    isLoading: Boolean(itemId) && !impersonationError && (!ready || isLoading),
    isPlatformAdmin: granted,
    canReadTenants: granted && data?.canReadTenants === true,
    canRenewCertificates: granted && data?.canRenewCertificates === true,
    canManageBanners: granted && data?.canManageBanners === true,
  };
};

export const usePlatformTenants = (query: IGetPlatformTenantsQuery, enabled = true) =>
  useQuery({
    queryKey: [...PLATFORM_ADMIN_KEY, "tenants", query],
    queryFn: () => platformAdminService.getTenants(query),
    enabled,
    retry: false,
    // Keeps the current page on screen while the next one loads, so paging does not flash empty.
    placeholderData: keepPreviousData,
  });

/** Renews one tenant's certificate, then reloads the tenant list so the new expiry shows. */
export const useRenewTenantCertificate = () => {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (tenantId: string) => platformAdminService.renewCertificate(tenantId),
    onSettled: () =>
      queryClient.invalidateQueries({ queryKey: [...PLATFORM_ADMIN_KEY, "tenants"] }),
  });
};
