import "@/pages/console/console.css";
import "@/layouts/project-overview/project.css";
import "@/styles/frost-pages.css";
import { useLayoutEffect, useRef, useState } from "react";
import { AUTHENTICATION_NAV_GROUPS } from "@/constants/authentication-nav";
import { Button } from "@/components/ui-kits/button/button";
import { PageHeader } from "@/components/page-header/page-header";
import {
  Dialog,
  DialogContent,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { EmailConfiguration } from "@blocks-communication/mail/email/email-configure/email-configure";
import { Settings } from "lucide-react";
import { parseAsBoolean, useQueryState } from "nuqs";
import { Link, Outlet, useLocation } from "react-router";
import { useScopedPath } from "@seliseblocks/genesis-os/hooks";
import { useT } from "@seliseblocks/genesis-os";
import { PrimaryButton } from "@/components/action-buttons/primary-button";
import { AddRole } from "@blocks-idp/iam/modules/role-management";
import {
  ActivityRefreshHeader,
  AddConfigurationHeader,
} from "@blocks-idp/iam/modules/signup-link-management";
import {
  AddOrganization,
  OrganizationConfig,
} from "@blocks-idp/iam/modules/organization-management";
import { InviteUser } from "@blocks-idp/iam/modules/user-management";

export const AuthenticationConfigLayout = () => {
  const { t } = useT("os.idp.auth");
  const { pathname } = useLocation();
  const scoped = useScopedPath();
  const currentPath = pathname.split("/").pop() ?? "config";

  // Shared via URL — the email-template child route reads the same key to know when to open
  const [configureOpen, setConfigureOpen] = useQueryState(
    "configure",
    parseAsBoolean.withDefault(false),
  );

  const currentItem = AUTHENTICATION_NAV_GROUPS.flatMap((g) => g.items).find(
    (item) => item.value === currentPath,
  );

  const isSettingsPath = currentPath === "config";

  // The shell above this layout (e.g. DashboardLayout/ConsoleLayout) doesn't
  // always give us a definite height to resolve `h-full` against, which left
  // the inner scroll container free to grow with the Outlet content and push
  // the whole page into document-level scroll. Measure the distance from the
  // top of the viewport to this layout's root on mount and on every resize —
  // that distance is whatever fixed chrome (global header, breadcrumbs, etc.)
  // sits above the auth shell, and the layout should hug the remaining viewport.
  const rootRef = useRef<HTMLDivElement>(null);
  const [topOffset, setTopOffset] = useState(0);

  useLayoutEffect(() => {
    const measure = () => {
      const node = rootRef.current;
      if (!node) return;
      const next = Math.max(0, Math.round(node.getBoundingClientRect().top));
      setTopOffset((prev) => (prev === next ? prev : next));
    };
    measure();
    window.addEventListener("resize", measure);
    return () => window.removeEventListener("resize", measure);
  }, []);

  const headerActions = (
    <>
      {currentPath === "users" && <InviteUser />}
      {currentPath === "organizations" && (
        <>
          <OrganizationConfig />
          <AddOrganization />
        </>
      )}
      {currentPath === "roles" && <AddRole />}
      {currentPath === "signup-link-configurations" && <AddConfigurationHeader />}
      {currentPath === "signup-link-activity" && <ActivityRefreshHeader />}
      {currentPath === "permissions" && (
        <Link to={scoped("iam/permission-detail/new")}>
          <PrimaryButton label={t("AUTHENTICATION_CONFIG.ADD_PERMISSION")} />
        </Link>
      )}
      {currentPath === "email-template" && (
        <Button
          variant="outline"
          size="default"
          className="gap-1 text-sm font-medium"
          onClick={() => setConfigureOpen(true)}
        >
          <Settings className="h-5 w-5" />
          <span className="sr-only sm:not-sr-only">{t("AUTHENTICATION_CONFIG.CONFIGURE")}</span>
        </Button>
      )}
    </>
  );

  return (
    <>
      <div
        ref={rootRef}
        className="flex min-h-0 flex-col overflow-hidden"
        style={topOffset ? { height: `calc(100vh - ${topOffset}px)` } : undefined}
      >
        {/* Blocks One frosted look, as in secret management: the scroll container carries the
            dotted paper so it stays put behind the glass cards (console.css + frost-pages.css). */}
        <div className="os-console os-frost-pages frost-backdrop frost-scope flex-1 overflow-y-auto px-5 pb-8 pt-5 sm:px-8 lg:pb-10 lg:pt-6">
          {!isSettingsPath && currentItem && (
            <PageHeader
              title={currentItem.label}
              description={currentItem.desc}
              actions={headerActions}
            />
          )}
          <Outlet />
        </div>
      </div>

      <Dialog open={configureOpen ?? false} onOpenChange={(open) => setConfigureOpen(open)}>
        <DialogContent className="max-h-[90vh] max-w-3xl overflow-y-auto">
          <DialogHeader>
            <DialogTitle>{t("AUTHENTICATION_CONFIG.EMAIL_CONFIGURATION")}</DialogTitle>
          </DialogHeader>
          <EmailConfiguration />
        </DialogContent>
      </Dialog>
    </>
  );
};
