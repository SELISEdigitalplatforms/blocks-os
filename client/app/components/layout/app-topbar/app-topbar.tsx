import { AppSwitcher, Notification, UserDropdownMenu } from "@seliseblocks/genesis-os/components";
import { useLocation } from "react-router";
import { SidebarTrigger } from "@/components/ui-kits/sidebar/sidebar";
import { type NavSection } from "@/models/nav-models";
import { cn } from "@/lib/utils";
// import { BlocksAgentSheet } from "./blocks-agent-sheet";
import { TopbarBreadcrumbs } from "./topbar-breadcrumbs";

type AppTopbarProps = {
  /** Drives the breadcrumb trail. Empty on the console shell. */
  sections?: NavSection[];
  /**
   * Whether to render the drawer trigger. False on the console shell, which has
   * no sidebar — `useSidebar()` throws outside a `SidebarProvider`.
   */
  showSidebarTrigger?: boolean;
};

export function AppTopbar({ sections = [], showSidebarTrigger = true }: AppTopbarProps) {
  const { pathname } = useLocation();
  const isSetupFlow = pathname === "/app/create-project" || pathname === "/app/data-migration";

  return (
    <header
      className={cn(
        "relative flex h-16 shrink-0 items-center justify-between gap-4 bg-surface-app px-5 md:px-8",
        !isSetupFlow && "border-b border-border",
        isSetupFlow &&
          "md:before:absolute md:before:inset-y-0 md:before:left-0 md:before:w-[280px] md:before:border-r md:before:border-border md:before:bg-card lg:before:w-[320px]",
      )}
    >
      <div className="relative z-[1] flex min-w-0 items-center gap-3">
        {showSidebarTrigger ? <SidebarTrigger className="h-9 w-9 rounded-lg md:hidden" /> : null}
        <TopbarBreadcrumbs sections={sections} />
      </div>

      <div className="relative z-[1] flex shrink-0 items-center gap-2">
        {/* <BlocksAgentSheet /> */}
        <Notification />
        {/* Shown or hidden per application: `showAppSwitcher` on BlocksAppLayout's config. */}
        <AppSwitcher />
        {!showSidebarTrigger ? (
          <div className="ml-4">
            <UserDropdownMenu />
          </div>
        ) : null}
      </div>
    </header>
  );
}
