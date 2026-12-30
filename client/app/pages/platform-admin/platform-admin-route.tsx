import type { ReactNode } from "react";
import { Navigate, useParams } from "react-router";
import { AppLoadingSpinner } from "@seliseblocks/genesis-os/components";
import { usePlatformAdminAccess } from "@/pages/platform-admin/use-platform-admin";

/** What a platform admin page needs the server to have granted. */
export type PlatformAdminCapability = "canReadTenants" | "canManageBanners";

/**
 * Guards the platform admin pages against a typed URL or an old bookmark: anyone the server does
 * not confirm as a platform admin with the page's permission goes back to the environment's
 * dashboard, before any platform admin request is made. The server refuses the data either way;
 * this stops a page of failed requests, it is not the security boundary.
 */
export function PlatformAdminRoute({
  children,
  capability = "canReadTenants",
}: Readonly<{ children: ReactNode; capability?: PlatformAdminCapability }>) {
  const { itemId } = useParams();
  const access = usePlatformAdminAccess(itemId);

  if (access.isLoading) return <AppLoadingSpinner />;
  if (!access[capability])
    return <Navigate to={itemId ? `/app/${itemId}/dashboard` : "/app"} replace />;
  return <>{children}</>;
}

/**
 * `/platform-admin` itself: the first page the caller may open, All tenants before Banners, or the
 * environment's dashboard when neither.
 */
export function PlatformAdminIndexRedirect() {
  const { itemId } = useParams();
  const { isLoading, canReadTenants, canManageBanners } = usePlatformAdminAccess(itemId);

  if (isLoading) return <AppLoadingSpinner />;
  if (canReadTenants) return <Navigate to="tenants" replace />;
  if (canManageBanners) return <Navigate to="banners" replace />;
  return <Navigate to={itemId ? `/app/${itemId}/dashboard` : "/app"} replace />;
}
