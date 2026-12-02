import type { ReactNode } from "react";
import { Navigate, useParams } from "react-router";
import { AppLoadingSpinner } from "@seliseblocks/genesis-os/components";
import { usePlatformAdminAccess } from "@/pages/platform-admin/use-platform-admin";

/**
 * Guards the platform admin pages against a typed URL or an old bookmark: anyone the server does
 * not confirm as a platform admin goes back to the environment's dashboard, before any platform
 * admin request is made. The server refuses the data either way; this stops a page of failed
 * requests, it is not the security boundary.
 */
export function PlatformAdminRoute({ children }: Readonly<{ children: ReactNode }>) {
  const { itemId } = useParams();
  const { isLoading, canReadTenants } = usePlatformAdminAccess(itemId);

  if (isLoading) return <AppLoadingSpinner />;
  if (!canReadTenants)
    return <Navigate to={itemId ? `/app/${itemId}/dashboard` : "/app"} replace />;
  return <>{children}</>;
}
