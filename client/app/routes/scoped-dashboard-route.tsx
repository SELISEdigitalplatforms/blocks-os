import { useT } from "@seliseblocks/genesis-os";
import { DashboardRoute } from "@seliseblocks/genesis-os/layouts";
import type { ComponentProps } from "react";
import { useMemo } from "react";
import { useParams } from "react-router";
import { platformAdminMenusFor } from "@/constants/navigation-menus";
import { useEnvironmentAccess } from "@/hooks/use-environment-access";
import { FeatureAccessContext } from "@/lib/feature-access/feature-access-context";
import { menusForAccess } from "@/lib/feature-access/menu-access";
import type { Menu } from "@/models/menu-models";
import { usePlatformAdminAccess } from "@/pages/platform-admin/use-platform-admin";

type DashboardRouteProps = ComponentProps<typeof DashboardRoute>;

/**
 * Genesis `DashboardRoute` copies each menu (`{ ...menu }`) to scope its path, which reads the
 * name getters once and freezes them. It never re-renders on a language change, so the sidebar
 * kept the old language — even after collapsing and re-opening a section. Subscribing here
 * re-renders it, and the fresh copies pick up the new texts.
 *
 * It also adds the platform admin menus, only when the server says the caller is a platform admin
 * (impersonated into the root tenant) with read-tenants or manage-banners, and each page only with
 * its own permission. Hiding them is not the security boundary: every platform admin endpoint
 * checks the caller again.
 *
 * The sidebar follows the member's access in this environment (SPEC37): entries whose feature the
 * member does not hold are left out. Until the access is known only the entries every member sees
 * are passed, so a menu is never shown and then taken away. The access is provided to the pages
 * below, which render a control only when its operation is held. The API checks every call again.
 */
export function ScopedDashboardRoute(props: DashboardRouteProps) {
  useT("os.shared");
  const { itemId } = useParams();
  const { canReadTenants, canManageBanners } = usePlatformAdminAccess(itemId);
  const access = useEnvironmentAccess();
  const { status, holdsAny } = access;

  const navigationMenus = useMemo(() => {
    const adminMenus = platformAdminMenusFor({ canReadTenants, canManageBanners });
    const menus = [...(props.navigationMenus as Menu[]), ...adminMenus];
    const visible = menusForAccess(menus, status === "ready" ? holdsAny : () => false);
    return visible as DashboardRouteProps["navigationMenus"];
  }, [canReadTenants, canManageBanners, props.navigationMenus, status, holdsAny]);

  return (
    <FeatureAccessContext.Provider value={access}>
      <DashboardRoute {...props} navigationMenus={navigationMenus} />
    </FeatureAccessContext.Provider>
  );
}
