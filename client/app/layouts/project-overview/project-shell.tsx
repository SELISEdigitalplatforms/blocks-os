import { projectText } from "@/layouts/project-overview/project-text";
import { useEffect, useState, type ReactNode } from "react";
import {
  Home,
  Menu as MenuIcon,
  Search,
  Sun,
  Moon,
  Monitor,
  UserRound,
  ChevronsUpDown,
  LogOut,
  UserRoundCog,
  FolderOpen,
} from "lucide-react";
import { Link, useLocation, useParams } from "react-router";
import { Logo, Notification } from "@seliseblocks/genesis-os/components";
import { SidebarLanguageSelector } from "@/components/layout/app-sidebar/sidebar-language-selector";
import { useLogo, useTheme, useSignOut } from "@seliseblocks/genesis-os/hooks";
import { useUserStore } from "@seliseblocks/genesis-os/store";
import type { Menu } from "@seliseblocks/genesis-os/types";
import { Sheet, SheetContent, SheetTitle, SheetTrigger } from "@/components/ui-kits/sheet/sheet";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from "@/components/ui-kits/dropdown-menu/dropdown-menu";
import { useGetProjects } from "@/hooks/use-project";
import { cn } from "@/lib/utils";
import { ProjectSwitcher } from "./project-switcher";
import { formatShortcut } from "@/pages/console/palette";
import { ProjectCommands } from "./project-commands";
import { useT, tStatic } from "@seliseblocks/genesis-os";
import "@/pages/console/console.css";
import "./project.css";

const PROJECT_MENUS = new Set([
  "environments",
  "people",
  "repositories",
  "settings",
  "subscription-usage",
]);
const text = (key: string) => tStatic("os.project-layout", key);

export function AppearanceAndProfile() {
  const { theme, setTheme } = useTheme();
  const user = useUserStore((state) => state.userDetails);
  const signOut = useSignOut();
  const fullName = [user?.firstName, user?.lastName].filter(Boolean).join(" ") || "—";
  const initials = `${user?.firstName?.[0] ?? ""}${user?.lastName?.[0] ?? ""}`.toUpperCase();
  return (
    <div className="flex flex-col gap-3">
      <div className="flex items-end gap-2 px-1">
        <div className="flex shrink-0 flex-col gap-1.5">
          <p className="px-1 text-xs font-medium text-muted-foreground">{text("APPEARANCE")}</p>
          <div
            role="group"
            aria-label={text("APPEARANCE")}
            className="flex h-8 gap-0.5 rounded-sm p-0.5 shadow-surface-ring"
          >
            {[
              { value: "light", Icon: Sun, label: "LIGHT_THEME" },
              { value: "dark", Icon: Moon, label: "DARK_THEME" },
              { value: "system", Icon: Monitor, label: "SYSTEM_THEME" },
            ].map(({ value, Icon, label }) => (
              <button
                key={value}
                type="button"
                aria-label={text(label)}
                aria-pressed={theme === value}
                onClick={() => setTheme(value as typeof theme)}
                className="flex h-7 w-7 items-center justify-center rounded-[6px] text-muted-foreground hover:bg-surface-warm focus-visible:ring-2 focus-visible:ring-ring aria-pressed:bg-primary/[0.12] aria-pressed:text-primary"
              >
                <Icon className="h-3.5 w-3.5" aria-hidden="true" />
              </button>
            ))}
          </div>
        </div>
        <div className="flex min-w-0 flex-1 flex-col gap-1.5">
          <p className="px-1 text-xs font-medium text-muted-foreground">{text("LANGUAGE")}</p>
          <SidebarLanguageSelector />
        </div>
      </div>
      <div className="border-t border-border/60 pt-2">
        <DropdownMenu>
          <DropdownMenuTrigger asChild>
            <button
              type="button"
              aria-label={text("OPEN_USER_MENU")}
              className="flex w-full items-center gap-2.5 rounded-sm px-2 py-1.5 text-left transition-colors hover:bg-surface-warm focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
            >
              {user?.profileImageUrl ? (
                <img
                  src={user.profileImageUrl}
                  alt=""
                  className="h-8 w-8 shrink-0 rounded-full object-cover ring-1 ring-border"
                />
              ) : (
                <span className="flex h-8 w-8 shrink-0 items-center justify-center rounded-full bg-primary/15 text-xs font-semibold text-primary">
                  {initials || <UserRound className="h-4 w-4" aria-hidden="true" />}
                </span>
              )}
              <span className="min-w-0 flex-1">
                <span className="block truncate text-[13px] font-medium text-high-emphasis">
                  {fullName}
                </span>
                <span className="block truncate text-[11px] text-muted-foreground">
                  {user?.email}
                </span>
              </span>
              <ChevronsUpDown
                className="h-4 w-4 shrink-0 text-muted-foreground"
                aria-hidden="true"
              />
            </button>
          </DropdownMenuTrigger>
          <DropdownMenuContent side="top" align="start" className="w-56">
            <DropdownMenuItem asChild>
              <Link to="/app/profile">
                <UserRoundCog className="mr-2 h-4 w-4" />
                {text("VIEW_PROFILE")}
              </Link>
            </DropdownMenuItem>
            <DropdownMenuItem onClick={signOut}>
              <LogOut className="mr-2 h-4 w-4" />
              {text("SIGN_OUT")}
            </DropdownMenuItem>
          </DropdownMenuContent>
        </DropdownMenu>
      </div>
    </div>
  );
}

export function ProjectShell({
  children,
  navigationMenus,
}: {
  children: ReactNode;
  navigationMenus: Menu[];
}) {
  useT("os.project-layout");
  const [drawerOpen, setDrawerOpen] = useState(false);
  const [commandsOpen, setCommandsOpen] = useState(false);
  const { pathname } = useLocation();
  const { tenantGroupId } = useParams();
  const { appLightLogo, appDarkLogo } = useLogo();
  const { data } = useGetProjects({ tenantGroupId, enabled: !!tenantGroupId });
  const projectName = data?.find((group) => group.tenantGroupId === tenantGroupId)?.projects[0]
    ?.name;
  const blocked = (() => {
    try {
      return JSON.parse(import.meta.env.BLOCKS_BLOCKED_MENU || "[]") as string[];
    } catch {
      return [];
    }
  })();
  const menus = navigationMenus.filter(
    (menu): menu is Extract<Menu, { type: "menu" }> =>
      menu.type === "menu" &&
      PROJECT_MENUS.has(menu.id) &&
      !menu.disabled &&
      !blocked.includes(menu.id),
  );
  const active = [...menus]
    .sort((a, b) => b.path.length - a.path.length)
    .find((menu) => pathname === menu.path || pathname.startsWith(`${menu.path}/`));
  const keys = formatShortcut({ key: "k", mod: true });
  const caps = keys.includes("+") ? keys.split("+") : [...keys];
  useEffect(() => {
    const listener = (event: KeyboardEvent) => {
      if ((event.metaKey || event.ctrlKey) && event.key.toLowerCase() === "k") {
        event.preventDefault();
        setCommandsOpen((open) => !open);
      }
    };
    window.addEventListener("keydown", listener);
    return () => window.removeEventListener("keydown", listener);
  }, []);

  const sidebar = (
    <>
      <div className="flex flex-col gap-4 px-4 pb-3 pt-4">
        <Link
          to="/app/console"
          onClick={() => setDrawerOpen(false)}
          aria-label={text("GO_TO_CONSOLE")}
          className="flex h-10 items-center px-3 focus-visible:ring-2 focus-visible:ring-ring"
        >
          <Logo
            lightSrc={appLightLogo}
            darkSrc={appDarkLogo}
            alt={projectText("UI_BLOCKS_OS")}
            className="h-auto w-[72px]"
          />
        </Link>
        <button
          type="button"
          onClick={() => {
            setDrawerOpen(false);
            setCommandsOpen(true);
          }}
          className="flex h-9 w-full items-center gap-2 rounded-sm bg-card px-2.5 text-left text-[13px] text-muted-foreground shadow-surface-ring hover:text-high-emphasis focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
        >
          <Search className="h-4 w-4 shrink-0" aria-hidden="true" />
          <span className="flex-1 truncate">{text("SEARCH_OR_JUMP")}</span>
          <span aria-hidden="true" className="flex shrink-0 gap-0.5">
            {caps.map((cap) => (
              <kbd
                key={cap}
                className="flex h-5 min-w-5 items-center justify-center rounded-[5px] border border-border bg-surface-warm px-1 font-sans text-[11px] font-medium"
              >
                {cap}
              </kbd>
            ))}
          </span>
        </button>
      </div>
      <div className="min-h-0 flex-1 overflow-y-auto px-4 pb-3">
        {projectName && (
          <section className="pb-2 pt-3">
            <p className="px-3 pb-1 text-[10px] font-semibold uppercase tracking-[0.1em] text-primary">
              {text("CURRENT_WORKSPACE")}
            </p>
            <div className="grid min-w-0 grid-cols-[16px_minmax(0,1fr)] items-center gap-x-2.5 px-3 py-1">
              <FolderOpen className="h-4 w-4 text-primary" aria-hidden="true" />
              <ProjectSwitcher
                projectName={projectName}
                currentTenantGroupId={tenantGroupId}
                showEnvironments={false}
                onNavigate={() => setDrawerOpen(false)}
              />
            </div>
          </section>
        )}
        <nav aria-label={text("PROJECT_NAVIGATION")} className="flex flex-col gap-1 pt-2">
          {menus.map((menu) => {
            const Icon = menu.icon;
            return (
              <Link
                key={menu.id}
                to={menu.path}
                onClick={() => setDrawerOpen(false)}
                aria-current={active?.id === menu.id ? "page" : undefined}
                className={cn(
                  "flex h-8 min-w-0 items-center gap-2.5 rounded-sm px-2.5 text-[13px] text-medium-emphasis transition-colors hover:bg-surface-warm hover:text-high-emphasis focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring",
                  active?.id === menu.id &&
                    "bg-primary/10 font-medium text-primary hover:bg-primary/15",
                )}
              >
                {Icon && (
                  <Icon
                    className={cn(
                      "h-4 w-4 shrink-0 text-muted-foreground",
                      active?.id === menu.id && "text-primary",
                    )}
                    aria-hidden="true"
                  />
                )}
                <span className="truncate">{menu.name}</span>
              </Link>
            );
          })}
        </nav>
      </div>
      <div className="shrink-0 border-t border-border/70 px-3 pb-3 pt-2">
        <AppearanceAndProfile />
      </div>
    </>
  );

  return (
    <div className="os-project-shell flex h-svh w-full overflow-hidden bg-surface-app">
      <aside className="hidden w-64 shrink-0 flex-col border-r border-border/70 bg-sidebar-background md:flex">
        {sidebar}
      </aside>
      <div className="flex min-w-0 flex-1 flex-col overflow-hidden">
        <header className="flex h-16 shrink-0 items-center justify-between gap-4 border-b border-border bg-surface-app px-5 md:px-8">
          <div className="flex min-w-0 items-center gap-3">
            <Sheet open={drawerOpen} onOpenChange={setDrawerOpen}>
              <SheetTrigger asChild>
                <button
                  type="button"
                  aria-label={text("OPEN_NAVIGATION")}
                  className="flex h-9 w-9 items-center justify-center rounded-lg hover:bg-surface-warm focus-visible:ring-2 focus-visible:ring-ring md:hidden"
                >
                  <MenuIcon className="h-4 w-4" />
                </button>
              </SheetTrigger>
              <SheetContent side="left" className="os-project-shell flex w-64 flex-col gap-0 p-0">
                <SheetTitle className="sr-only">{text("PROJECT_NAVIGATION")}</SheetTitle>
                {sidebar}
              </SheetContent>
            </Sheet>
            <nav
              aria-label={text("BREADCRUMB")}
              className="flex min-w-0 items-center gap-3 text-[13px] text-muted-foreground"
            >
              <Link
                to="/app/console"
                aria-label={text("HOME")}
                className="hidden shrink-0 hover:text-high-emphasis md:inline-flex"
              >
                <Home className="h-3.5 w-3.5" />
              </Link>
              <span className="hidden text-low-emphasis md:inline" aria-hidden="true">
                /
              </span>
              <span aria-current="page" className="truncate font-medium text-high-emphasis">
                {active?.name ?? projectName ?? text("PROJECT")}
              </span>
            </nav>
          </div>
          <Notification />
        </header>
        <div className="min-h-0 flex-1 overflow-x-hidden overflow-y-auto">
          <div className="os-console os-project-pages frost-backdrop frost-scope min-h-full">
            {children}
          </div>
        </div>
      </div>
      <ProjectCommands open={commandsOpen} onOpenChange={setCommandsOpen} menus={menus} />
    </div>
  );
}
