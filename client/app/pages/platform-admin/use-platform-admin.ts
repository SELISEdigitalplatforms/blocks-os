import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import {
  IGetPlatformTenantsQuery,
  platformAdminService,
} from "@/pages/platform-admin/platform-admin.service";

const PLATFORM_ADMIN_KEY = ["identifier", "platform-admin"] as const;

/**
 * Whether the platform admin menu may show for the environment in the URL.
 *
 * Keyed by the environment (`itemId`): the answer depends on the impersonated tenant, so
 * switching environments asks again. While loading, and on any error, the answer is "no":
 * the menu never flashes for a caller the server would refuse.
 */
export const usePlatformAdminAccess = (itemId?: string) => {
  const { data, isLoading } = useQuery({
    queryKey: [...PLATFORM_ADMIN_KEY, "access", itemId],
    queryFn: () => platformAdminService.getAccess(),
    enabled: Boolean(itemId),
    retry: false,
    staleTime: 60 * 1000,
  });

  return {
    isLoading: Boolean(itemId) && isLoading,
    isPlatformAdmin: data?.isPlatformAdmin === true,
    canReadTenants: data?.isPlatformAdmin === true && data?.canReadTenants === true,
    canRenewCertificates: data?.isPlatformAdmin === true && data?.canRenewCertificates === true,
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
