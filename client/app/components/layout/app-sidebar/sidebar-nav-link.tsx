import { Link } from "react-router";
import { cn } from "@/lib/utils";
import { SidebarMenuButton } from "@/components/ui-kits/sidebar/sidebar";
import { useIsActiveMenu } from "@/hooks/use-active-menu";
import { type MenuItem } from "@/models/menu-models";

type SidebarNavLinkProps = {
  item: MenuItem;
  /** Called after navigating, so the mobile drawer can close itself. */
  onNavigate?: () => void;
};

/**
 * One sidebar row. Quiet at rest (muted icon, medium-emphasis text), a warm tint on hover, and
 * for the current page a soft primary tint with the name in primary.
 */
export function SidebarNavLink({ item, onNavigate }: SidebarNavLinkProps) {
  const { isActivePath } = useIsActiveMenu(item.path);
  const Icon = item.icon;

  return (
    <SidebarMenuButton
      asChild
      isActive={isActivePath}
      tooltip={item.desc}
      className={cn(
        "relative h-8 w-full gap-2.5 rounded-sm px-2.5 text-[13px] text-medium-emphasis",
        "transition-colors duration-150 ease-in-out",
        "[&>svg]:h-4 [&>svg]:w-4 [&>svg]:shrink-0 [&>svg]:text-muted-foreground",
        "hover:bg-surface-warm hover:text-high-emphasis hover:[&>svg]:text-high-emphasis",
        "data-[active=true]:bg-primary/10 data-[active=true]:font-medium data-[active=true]:text-primary",
        "data-[active=true]:[&>svg]:text-primary",
        "data-[active=true]:hover:bg-primary/15 data-[active=true]:hover:text-primary",
      )}
    >
      <Link to={item.path} onClick={onNavigate}>
        {Icon ? <Icon aria-hidden="true" /> : null}
        <span className="flex-1 truncate">{item.name}</span>
        {item.badge ? (
          <span className="rounded-full bg-lavender-soft px-1.5 py-0.5 text-[10px] font-medium uppercase tracking-wide text-medium-emphasis">
            {item.badge}
          </span>
        ) : null}
      </Link>
    </SidebarMenuButton>
  );
}
