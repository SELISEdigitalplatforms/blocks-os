import { createContext, useContext, useMemo, type ReactNode } from "react";
import { UNSAFE_LocationContext } from "react-router";
import { PageHeader } from "@/components/page-header/page-header";
import { type Menu } from "@/models/menu-models";
import { type NavSection } from "@/models/nav-models";

/** The sidebar's sections, provided by the shell so a page can name itself from its menu entry. */
export const NavSectionsContext = createContext<NavSection[]>([]);

type MenuEntry = Extract<Menu, { type: "menu" }>;

/** The deepest menu entry whose path the current route starts with (a list keeps its detail pages). */
export function useActiveMenuEntry(): MenuEntry | undefined {
  const sections = useContext(NavSectionsContext);
  // Read through the context rather than `useLocation`, which throws outside a router: a page
  // rendered on its own (in a test, say) just gets no header.
  const pathname = useContext(UNSAFE_LocationContext)?.location?.pathname ?? "";
  return useMemo(() => {
    let best: MenuEntry | undefined;
    const visit = (items: Menu[] | undefined) => {
      for (const item of items ?? []) {
        if (item.type !== "menu") continue;
        const matches = pathname === item.path || pathname.startsWith(`${item.path}/`);
        if (matches && (!best || item.path.length > best.path.length)) best = item;
        visit(item.children);
      }
    };
    for (const section of sections) visit(section.items);
    return best;
  }, [sections, pathname]);
}

/**
 * The page title and one-line description, as on the secret-management pages (`PageHeader`),
 * taken from the sidebar entry for the current route so every page names itself the way the
 * navigation does. `title` / `description` override it; nothing renders outside a known entry.
 */
export function RoutePageHeader({
  title,
  description,
  actions,
  titleSuffix,
  className,
}: Readonly<{
  title?: string;
  description?: string;
  actions?: ReactNode;
  /** Beside the title, e.g. the data gateway's endpoint chip. */
  titleSuffix?: ReactNode;
  className?: string;
}>) {
  const entry = useActiveMenuEntry();
  const heading = title ?? entry?.name;
  if (!heading) return null;
  return (
    <PageHeader
      title={heading}
      description={description ?? entry?.desc ?? ""}
      actions={actions}
      titleSuffix={titleSuffix}
      className={className}
    />
  );
}

/** `PageHeader`'s title style, for page titles that sit in a page's own header row. */
export const PAGE_TITLE_CLASS =
  "text-xl font-semibold tracking-tight text-high-emphasis sm:text-2xl";
/** `PageHeader`'s description style. */
export const PAGE_DESCRIPTION_CLASS = "text-sm text-muted-foreground";

/**
 * A page's title and description in `PageHeader`'s style, for a page that lays out its own header
 * row (actions beside it). The description is the sidebar entry's unless given; an empty string
 * leaves it out (a page under an entry whose description would not fit it).
 */
export function RouteTitle({
  title,
  description,
  className,
}: Readonly<{ title: ReactNode; description?: string; className?: string }>) {
  const entry = useActiveMenuEntry();
  const text = description ?? entry?.desc ?? "";
  return (
    <div className={className ? `min-w-0 space-y-1 ${className}` : "min-w-0 space-y-1"}>
      <h1 className={PAGE_TITLE_CLASS}>{title}</h1>
      {text && <p className={PAGE_DESCRIPTION_CLASS}>{text}</p>}
    </div>
  );
}
