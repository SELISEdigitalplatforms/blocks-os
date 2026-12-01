import { useT } from "@seliseblocks/genesis-os";
import { ImpersonationChecker, ImpersonationSynchronizer } from "@seliseblocks/genesis-os/guards";
import { Navigate, Outlet, useParams } from "react-router";
import { AppShell } from "@/layouts/app-shell/app-shell";
import { withScopedItemId } from "@/lib/nav/scope-menus";
import { type Menu } from "@/models/menu-models";

// Menu paths owned by another scope (handled by their own route wrapper) that must not be
// rewritten with this subtree's itemId.
const EXCLUDE_PREFIXES = ["/app/project"];

/**
 * The `/app/:itemId/*` shell in the Blocks One look (`AppShell`), replacing genesis
 * `DashboardRoute`: the same itemId scoping of the menus and the same impersonation guards, with
 * Blocks One's sidebar, top bar and palette instead of genesis's chrome.
 *
 * Menu names are getters that `withScopedItemId` reads once when it copies each menu; subscribing
 * to the namespace re-renders on a language change so the copies pick up the new texts.
 */
export function ScopedDashboardRoute({ navigationMenus }: Readonly<{ navigationMenus: Menu[] }>) {
  useT("os.shared");
  const { itemId } = useParams();

  if (!itemId) return <Navigate to="/app/console" replace />;

  return (
    <ImpersonationChecker>
      <ImpersonationSynchronizer>
        <AppShell navigationMenus={withScopedItemId(navigationMenus, itemId, EXCLUDE_PREFIXES)}>
          <Outlet />
        </AppShell>
      </ImpersonationSynchronizer>
    </ImpersonationChecker>
  );
}
