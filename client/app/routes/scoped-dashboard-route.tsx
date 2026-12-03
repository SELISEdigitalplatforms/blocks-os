import { useT } from "@seliseblocks/genesis-os";
import { DashboardRoute } from "@seliseblocks/genesis-os/layouts";
import type { ComponentProps } from "react";
import { useMemo } from "react";
import { useParams } from "react-router";
import { platformAdminMenus } from "@/constants/navigation-menus";
import { usePlatformAdminAccess } from "@/pages/platform-admin/use-platform-admin";

type DashboardRouteProps = ComponentProps<typeof DashboardRoute>;

/**
 * Genesis `DashboardRoute` copies each menu (`{ ...menu }`) to scope its path, which reads the
 * name getters once and freezes them. It never re-renders on a language change, so the sidebar
 * kept the old language — even after collapsing and re-opening a section. Subscribing here
 * re-renders it, and the fresh copies pick up the new texts.
 *
 * It also adds the platform admin menus, only when the server says the caller is a platform admin
 * (impersonated into the root tenant, with the read-tenants permission). Hiding them is not the
 * security boundary: every platform admin endpoint checks the caller again.
 */
export function ScopedDashboardRoute(props: DashboardRouteProps) {
  useT("os.shared");
  const { itemId } = useParams();
  const { canReadTenants } = usePlatformAdminAccess(itemId);

  const navigationMenus = useMemo(
    () =>
      canReadTenants
        ? ([
            ...props.navigationMenus,
            ...platformAdminMenus,
          ] as DashboardRouteProps["navigationMenus"])
        : props.navigationMenus,
    [canReadTenants, props.navigationMenus],
  );

  return <DashboardRoute {...props} navigationMenus={navigationMenus} />;
}
