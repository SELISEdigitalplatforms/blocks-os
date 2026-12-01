import { useState, type ReactNode } from "react";
import { useLocation } from "react-router";
import { ChevronRight, Pin, RotateCcw, type LucideIcon } from "lucide-react";
import { cn } from "@/lib/utils";
import { Button } from "@/layouts/project-overview/project-button";
import {
  Collapsible,
  CollapsibleContent,
  CollapsibleTrigger,
} from "@/components/ui-kits/collapsible/collapsible";
import { SidebarMenu, SidebarMenuItem } from "@/components/ui-kits/sidebar/sidebar";
import {
  arrangeSections,
  favoriteEntries,
  favoriteKey,
  withoutPinned,
  type FavoriteEntry,
} from "@/lib/nav/sidebar-layout";
import { useSidebarPreferences } from "@/lib/sidebar-preferences";
import { type MenuItem } from "@/models/menu-models";
import { type NavApp, type NavSection } from "@/models/nav-models";
import { SidebarNavLink } from "./sidebar-nav-link";
import { DragHandle, FOLD_WHILE_DRAGGING, SortableEntry, SortableList } from "./sidebar-sortable";

/** A page's pin: whether it's pinned, and how to flip that. */
type Pins = {
  has: (item: MenuItem) => boolean;
  toggle: (item: MenuItem) => void;
};

type SidebarNavGroupProps = {
  section: NavSection;
  open: boolean;
  onOpenChange: (open: boolean) => void;
  onNavigate?: () => void;
  /** Given for an app's sections, whose pages can be pinned. */
  pins?: Pins;
};

/** Which hover group reveals a set of controls: a block heading or a page row. */
type RevealGroup = "heading" | "menu-item";

/**
 * Row controls stay out of the way until their row is hovered or has keyboard focus, and are
 * always shown on touch widths, where there is no hover. Keyboard focus only: a link keeps
 * focus after it's clicked, and the page it opened shouldn't keep its controls up once the
 * pointer has left.
 */
const REVEAL: Record<RevealGroup, string> = {
  heading: "group-hover/heading:opacity-100 group-has-[:focus-visible]/heading:opacity-100",
  "menu-item": "group-hover/menu-item:opacity-100 group-has-[:focus-visible]/menu-item:opacity-100",
};

/**
 * The pin has no backdrop of its own, so while it shows (hover, keyboard focus, and always at
 * touch widths) the row's link — its first child — makes room for it, and its name truncates
 * short of it instead of running underneath.
 */
const ROOM_FOR_PIN = cn(
  "max-md:[&>:first-child]:pr-8",
  "[&:has(:focus-visible)>:first-child]:pr-8",
  "[&:hover>:first-child]:pr-8",
);

/**
 * What a pinned page is called: its palette name, since away from its app's heading "Settings"
 * would no longer say whose it is.
 */
const pinName = (entry: FavoriteEntry) => entry.item.paletteName ?? entry.item.name;

const holdsPage = (pathname: string, items: MenuItem[]) =>
  items.some((item) => pathname.startsWith(item.path));

/**
 * The sidebar's links: what precedes the apps (Overview), the person's pinned pages, then each
 * embedded app's block under its heading. Only single pages are pinned; a pinned page moves out
 * of its app's block to Pinned. Pins and app blocks are put in order by dragging, and Pinned
 * and each app block fold to their heading; all of it is saved in `useSidebarPreferences`.
 */
export function SidebarNavigation({
  sections,
  onNavigate,
}: {
  sections: NavSection[];
  onNavigate?: () => void;
}) {
  const { pathname, key } = useLocation();
  const {
    favorites,
    appOrder,
    collapsedApps,
    pinnedCollapsed,
    toggleFavorite,
    reorderFavorites,
    reorderApps,
    resetOrder,
    toggleAppCollapsed,
    togglePinnedCollapsed,
  } = useSidebarPreferences();
  const [selection, setSelection] = useState<{
    locationKey: string;
    sectionId: string | null;
  } | null>(null);
  // Discard manual expansion on navigation, including browser back/forward.
  if (selection && selection.locationKey !== key) setSelection(null);

  const { leading, apps } = arrangeSections(sections, appOrder);
  const pinned = favoriteEntries(apps, favorites);
  // A pinned page shows in Pinned only, not in its app's block too.
  const pins = new Set(favorites);
  const unpinnedApps = apps
    .map(({ app, sections: appSections }) => ({
      app,
      sections: withoutPinned(appSections, app, pins),
    }))
    .filter(({ sections: appSections }) => appSections.length > 0);

  // Prefer the most specific match when menu paths share a prefix.
  const activeSection = sections
    .filter((section) => section.label)
    .flatMap((section) =>
      section.items
        .filter((item) => pathname.startsWith(item.path))
        .map((item) => ({ id: section.id, path: item.path })),
    )
    .sort((a, b) => b.path.length - a.path.length)[0];
  const openSectionId = selection?.locationKey === key ? selection.sectionId : activeSection?.id;

  const navigate = () => {
    setSelection(null);
    onNavigate?.();
  };
  const group = (section: NavSection, app?: NavApp) => (
    <SidebarNavGroup
      key={section.id}
      section={section}
      open={section.id === openSectionId}
      onOpenChange={(open) =>
        setSelection({ locationKey: key, sectionId: open ? section.id : null })
      }
      onNavigate={navigate}
      pins={
        app && {
          has: (item) => favorites.includes(favoriteKey(app, item)),
          toggle: (item) => toggleFavorite(favoriteKey(app, item)),
        }
      }
    />
  );

  const pinnedByKey = new Map(pinned.map((entry) => [entry.key, entry]));
  const appsById = new Map(apps.map((block) => [block.app.id, block.app]));
  const pinnedHoldsCurrentPage = holdsPage(
    pathname,
    pinned.map((entry) => entry.item),
  );

  return (
    <>
      {leading.map((section) => group(section))}
      {pinned.length > 0 ? (
        // Closed off by a divider, like Overview above it, so where Pinned ends is plain.
        <div className="mb-1 flex shrink-0 flex-col border-b border-border/70 pb-2">
          <div className="group/heading flex h-7 shrink-0 items-center gap-1.5 px-3 text-[10px] font-bold uppercase tracking-[0.1em] text-primary">
            <div role="heading" aria-level={2} className="-ml-1 min-w-0">
              {/* Folds Pinned to this heading and back, as the app headings fold their blocks. */}
              <button
                type="button"
                aria-expanded={!pinnedCollapsed}
                onClick={togglePinnedCollapsed}
                className={cn(
                  "flex max-w-full items-center gap-1 rounded-sm px-1 py-0.5 uppercase",
                  "transition-opacity duration-150 hover:opacity-80",
                  "focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring",
                )}
              >
                <span className="truncate">Pinned</span>
                <ChevronRight
                  aria-hidden="true"
                  className={cn(
                    "h-3 w-3 shrink-0 transition-[transform,opacity] duration-150",
                    !pinnedCollapsed && "rotate-90 md:opacity-0",
                    REVEAL.heading,
                  )}
                />
              </button>
            </div>
            <span
              aria-label={`${pinned.length} pinned`}
              className="inline-flex h-4 min-w-4 shrink-0 items-center justify-center rounded-full bg-primary/10 px-1 tabular-nums tracking-normal"
            >
              {pinned.length}
            </span>
            {pinnedCollapsed && pinnedHoldsCurrentPage ? (
              <span aria-hidden="true" className="h-1.5 w-1.5 shrink-0 rounded-full bg-primary" />
            ) : null}
          </div>
          {pinnedCollapsed ? null : (
            <SortableList
              ids={pinned.map((entry) => entry.key)}
              nameOf={(id) => {
                const entry = pinnedByKey.get(id);
                return entry ? pinName(entry) : id;
              }}
              onReorder={reorderFavorites}
            >
              <SidebarMenu className="gap-0.5">
                {pinned.map((entry) => (
                  <PinnedEntry
                    key={entry.key}
                    entry={entry}
                    onNavigate={navigate}
                    onUnpin={() => toggleFavorite(entry.key)}
                  />
                ))}
              </SidebarMenu>
            </SortableList>
          )}
        </div>
      ) : null}
      <SortableList
        ids={unpinnedApps.map((block) => block.app.id)}
        nameOf={(id) => appsById.get(id)?.name ?? id}
        onReorder={reorderApps}
      >
        {unpinnedApps.map(({ app, sections: appSections }, index) => {
          const collapsed = collapsedApps.includes(app.id);
          return (
            <SortableEntry
              key={app.id}
              id={app.id}
              name={app.name}
              className={cn(
                "mb-1 flex shrink-0 flex-col gap-0.5 border-b border-border/70 pb-2",
                FOLD_WHILE_DRAGGING,
              )}
            >
              <SidebarHeading
                name={app.name}
                action={
                  index === 0 ? (
                    <Button
                      type="button"
                      variant="ghost"
                      size="icon"
                      className="ml-auto h-6 w-6 shrink-0 text-muted-foreground"
                      disabled={appOrder.length === 0}
                      onClick={resetOrder}
                      aria-label="Reset order"
                      title="Restore the default service order"
                    >
                      <RotateCcw aria-hidden="true" className="h-3 w-3" />
                    </Button>
                  ) : null
                }
                collapse={{
                  collapsed,
                  onToggle: () => toggleAppCollapsed(app.id),
                  holdsCurrentPage:
                    collapsed &&
                    holdsPage(
                      pathname,
                      appSections.flatMap((section) => section.items),
                    ),
                }}
              />
              {collapsed ? null : appSections.map((section) => group(section, app))}
            </SortableEntry>
          );
        })}
      </SortableList>
    </>
  );
}

/**
 * An embedded app's heading: its name, so pages several apps share a name for ("Settings",
 * "Usage", "Skills") read as that app's. It folds the app's block away and back, and carries
 * the handle that drags the block, shown on hover or keyboard focus.
 */
function SidebarHeading({
  name,
  collapse,
  action,
}: {
  name: string;
  action?: ReactNode;
  /** Folds the block to its heading; a dot marks a folded block that holds the current page. */
  collapse: { collapsed: boolean; onToggle: () => void; holdsCurrentPage: boolean };
}) {
  return (
    <div className="group/heading relative flex h-7 shrink-0 items-center gap-2 px-2.5">
      <DragHandle revealClassName={REVEAL.heading} />
      {/* Pulled left by the button's padding, so the name lines up with the rows below; a
          negative margin on the button itself would make this measure short and clip the name. */}
      <div role="heading" aria-level={2} className="-ml-1 min-w-0 max-w-[75%] shrink-0">
        <button
          type="button"
          aria-expanded={!collapse.collapsed}
          onClick={collapse.onToggle}
          className={cn(
            "text-[11px] font-semibold uppercase tracking-[0.08em] text-muted-foreground",
            "flex max-w-full items-center gap-1 rounded-sm px-1 py-0.5",
            "transition-colors duration-150 hover:text-high-emphasis",
            "focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring",
          )}
        >
          <span className="truncate">{name}</span>
          {collapse.holdsCurrentPage ? (
            <span aria-hidden="true" className="h-1.5 w-1.5 shrink-0 rounded-full bg-primary" />
          ) : null}
          <ChevronRight
            aria-hidden="true"
            className={cn(
              "h-3 w-3 shrink-0 transition-[transform,opacity] duration-150",
              // The arrow is the hint, so it shows while folded and otherwise on hover.
              !collapse.collapsed && "rotate-90 md:opacity-0",
              REVEAL.heading,
            )}
          />
        </button>
      </div>
      {action}
    </div>
  );
}

/** One pinned page under Pinned, by its palette name, draggable by its handle. */
function PinnedEntry({
  entry,
  onNavigate,
  onUnpin,
}: {
  entry: FavoriteEntry;
  onNavigate: () => void;
  onUnpin: () => void;
}) {
  const name = pinName(entry);
  return (
    <SortableEntry
      id={entry.key}
      name={name}
      as="li"
      data-sidebar="menu-item"
      className={cn("group/menu-item relative", ROOM_FOR_PIN)}
    >
      <SidebarNavLink item={{ ...entry.item, name }} onNavigate={onNavigate} />
      <DragHandle revealClassName={REVEAL["menu-item"]} />
      <PinToggle name={name} on onToggle={onUnpin} />
    </SortableEntry>
  );
}

/**
 * One labelled, collapsible group. A section with no label renders as a bare run
 * of links with no heading, which is how the top-level Overview entry appears.
 */
export function SidebarNavGroup({
  section,
  open,
  onOpenChange,
  onNavigate,
  pins,
}: SidebarNavGroupProps) {
  const { pathname } = useLocation();
  const items = (
    <SidebarMenu
      className={cn(
        "gap-0.5",
        // A group's pages sit indented under its header.
        section.label && "ml-4 w-auto pl-2",
      )}
    >
      {section.items.map((item) => (
        <SidebarMenuItem key={item.id} className={cn(pins && ROOM_FOR_PIN)}>
          <SidebarNavLink item={item} onNavigate={onNavigate} />
          {pins ? (
            <PinToggle name={item.name} on={pins.has(item)} onToggle={() => pins.toggle(item)} />
          ) : null}
        </SidebarMenuItem>
      ))}
    </SidebarMenu>
  );

  if (!section.label) {
    return (
      <div
        className={cn(
          section.items.some((item) => item.id === "overview-project") &&
            "mb-1 border-b border-border/70 pb-2",
        )}
      >
        {items}
      </div>
    );
  }

  return (
    <CollapsibleGroup
      label={section.label}
      icon={section.icon}
      open={open}
      onOpenChange={onOpenChange}
      holdsCurrentPage={holdsPage(pathname, section.items)}
    >
      {items}
    </CollapsibleGroup>
  );
}

/** A collapsible group: a header that opens and closes it. */
function CollapsibleGroup({
  label,
  icon: Icon,
  open,
  onOpenChange,
  holdsCurrentPage = false,
  children,
}: {
  label: string;
  icon?: LucideIcon;
  open: boolean;
  onOpenChange: (open: boolean) => void;
  /** Shown closed while holding the current page: the header reads as the way back to it. */
  holdsCurrentPage?: boolean;
  children: ReactNode;
}) {
  return (
    <Collapsible open={open} onOpenChange={onOpenChange}>
      <CollapsibleTrigger
        className={cn(
          "flex h-8 w-full items-center gap-2.5 rounded-sm px-2.5",
          "text-left text-[13px] text-medium-emphasis",
          "transition-colors duration-150 ease-in-out hover:bg-surface-warm hover:text-high-emphasis",
          "focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring",
          holdsCurrentPage && !open && "font-medium text-high-emphasis",
        )}
      >
        {Icon ? (
          <Icon
            aria-hidden="true"
            className={cn(
              "h-4 w-4 shrink-0 text-muted-foreground",
              holdsCurrentPage && !open && "text-primary",
            )}
          />
        ) : null}
        <span className="flex-1 truncate">{label}</span>
        <ChevronRight
          aria-hidden="true"
          className={cn(
            "h-3.5 w-3.5 shrink-0 text-muted-foreground transition-transform duration-200",
            open && "rotate-90",
          )}
        />
      </CollapsibleTrigger>
      <CollapsibleContent data-group-content="" className="py-0.5">
        {children}
      </CollapsibleContent>
    </Collapsible>
  );
}

/** A page's pin: an outline to pin it, filled in the accent once pinned (and to unpin). */
function PinToggle({ name, on, onToggle }: { name: string; on: boolean; onToggle: () => void }) {
  const label = on ? `Unpin ${name}` : `Pin ${name}`;
  return (
    <div
      className={cn(
        "absolute right-1 top-1/2 flex -translate-y-1/2 items-center transition-opacity duration-150",
        "md:opacity-0",
        REVEAL["menu-item"],
      )}
    >
      <button
        type="button"
        aria-label={label}
        title={label}
        onClick={(event) => {
          // Rows are links; the pin inside one must not follow it.
          event.preventDefault();
          event.stopPropagation();
          onToggle();
        }}
        className={cn(
          "flex h-6 w-6 items-center justify-center rounded-sm text-muted-foreground",
          "transition-colors duration-150 hover:text-high-emphasis",
          "focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring",
        )}
      >
        <Pin className={cn("h-3.5 w-3.5 rotate-45", on && "fill-current text-primary")} />
      </button>
    </div>
  );
}
