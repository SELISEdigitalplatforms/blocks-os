import {
  Sidebar,
  SidebarContent,
  SidebarFooter,
  SidebarHeader,
} from "@/components/ui-kits/sidebar/sidebar";
import { useSidebar } from "@/components/ui-kits/sidebar/use-sidebar";
import { type NavSection } from "@/models/nav-models";
import { useCommandPalette } from "../command-palette/command-palette-provider";
import { SidebarBrand } from "./sidebar-brand";
import { SidebarCommandButton } from "./sidebar-command-button";
import { SidebarNavigation } from "./sidebar-nav-group";
import { SidebarProfile } from "./sidebar-profile";
import { SidebarWorkspace } from "./sidebar-workspace";

/**
 * The application sidebar: brand, command trigger, workspace scope, nav groups,
 * and the profile block with theme and language controls.
 *
 * Fixed at 256px on desktop (`collapsible="offcanvas"` with no desktop trigger)
 * and a slide-over drawer below 768px, which the primitive renders as a Sheet.
 */
export function AppSidebar({ sections }: { sections: NavSection[] }) {
  const { isMobile, setOpenMobile } = useSidebar();
  const { setOpen: setCommandPaletteOpen } = useCommandPalette();

  // Following a link inside the drawer should dismiss it.
  const closeOnNavigate = isMobile ? () => setOpenMobile(false) : undefined;

  return (
    <Sidebar collapsible="offcanvas" className="border-r border-border/70">
      <SidebarHeader className="gap-4 px-4 pb-3 pt-4">
        <SidebarBrand />
        <SidebarCommandButton onClick={() => setCommandPaletteOpen(true)} />
      </SidebarHeader>

      {/* The list fades at its scrolling edges rather than being cut off by the header and
          footer. The 16px side padding is the gutter the drag handles sit in. */}
      <SidebarContent className="gap-0.5 px-4 pb-3 pt-0 [mask-image:linear-gradient(to_bottom,transparent,black_10px,black_calc(100%-16px),transparent)]">
        <SidebarWorkspace onNavigate={closeOnNavigate} />
        <SidebarNavigation sections={sections} onNavigate={closeOnNavigate} />
      </SidebarContent>

      <SidebarFooter className="shrink-0 gap-0 border-t border-border/70 px-3 pb-3 pt-2">
        <SidebarProfile />
      </SidebarFooter>
    </Sidebar>
  );
}
