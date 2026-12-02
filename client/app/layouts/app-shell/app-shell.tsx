import { type ReactNode } from "react";
import { SidebarInset, SidebarProvider } from "@/components/ui-kits/sidebar/sidebar";
import { AppSidebar } from "@/components/layout/app-sidebar/app-sidebar";
import { AppTopbar } from "@/components/layout/app-topbar/app-topbar";
import { BreadcrumbTrailProvider } from "@/components/layout/app-topbar/breadcrumb-titles-context";
import { CommandPaletteProvider } from "@/components/layout/command-palette/command-palette-provider";
import { useNavSections } from "@/hooks/use-nav-sections";
import { useSidebarPreferencesSync } from "@/hooks/use-sidebar-preferences-sync";
import { type Menu } from "@/models/menu-models";
import { NavSectionsContext } from "@/components/route-page-header/route-page-header";
import "@/layouts/project-overview/project.css";

/**
 * The project-scoped (`/app/:itemId/*`) chrome, as in Blocks One: the grouped sidebar with the
 * workspace switcher and profile, the breadcrumb top bar, and the ⌘K palette.
 */
export function AppShell({
  navigationMenus,
  children,
}: {
  navigationMenus: Menu[];
  children: ReactNode;
}) {
  const sections = useNavSections(navigationMenus);
  useSidebarPreferencesSync();

  return (
    <NavSectionsContext.Provider value={sections}>
      <BreadcrumbTrailProvider>
        <CommandPaletteProvider sections={sections}>
          {/* The project shell's scope (`project.css`): its corner radius and hairline ring, so the
            sidebar's search button and controls look the same as on /app/project. */}
          <SidebarProvider className="os-project-shell">
            <AppSidebar sections={sections} />
            <SidebarInset className="flex h-svh min-w-0 flex-col overflow-hidden bg-surface-app">
              <AppTopbar sections={sections} />
              <div
                data-slot="dashboard-main"
                className="min-h-0 flex-1 overflow-y-auto overflow-x-hidden"
              >
                {children}
              </div>
            </SidebarInset>
          </SidebarProvider>
        </CommandPaletteProvider>
      </BreadcrumbTrailProvider>
    </NavSectionsContext.Provider>
  );
}
