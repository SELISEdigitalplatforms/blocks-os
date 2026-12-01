import { type Menu, type MenuItem } from "@/models/menu-models";
import { type NavApp, type NavSection } from "@/models/nav-models";

const isMenuItem = (menu: Menu): menu is MenuItem => menu.type === "menu";

/**
 * Folds the flat `Menu[]` into the labelled, collapsible groups the sidebar renders.
 *
 * Two things open a section:
 *   1. A separator carrying a `label` — the items after it, up to the next
 *      separator, become its contents.
 *   2. A menu that has `children` — it becomes a section in its own right, titled
 *      with its own name and icon. This is the "promotion" the design calls for:
 *      the mockup's group header is an icon + label + chevron button with no link,
 *      which is exactly what a child-bearing menu already is.
 *
 * A separator carrying an `app` starts that embedded app's block: every section from
 * there on, labelled, promoted or bare, is tagged with it until another separator names
 * a different app.
 *
 * Sections that end up empty are dropped, so permission filtering upstream cannot
 * leave a dangling heading behind.
 */
export function groupMenus(menus: Menu[]): NavSection[] {
  const sections: NavSection[] = [];
  let current: NavSection | null = null;
  let app: NavApp | undefined;

  for (const menu of menus) {
    if (menu.type === "separator") {
      if (menu.app) app = { id: menu.id, name: menu.app };
      current = {
        id: menu.id,
        label: menu.label,
        icon: menu.icon,
        defaultOpen: menu.defaultOpen ?? true,
        items: [],
        ...(app ? { app } : {}),
      };
      sections.push(current);
      continue;
    }

    if (menu.children !== undefined) {
      // A parent, even if filtering emptied it. Its own path is a layout route
      // with nothing to show on its own, so an emptied parent renders nothing
      // rather than degrading into a dead link.
      const children = menu.children.filter(isMenuItem);
      if (children.length > 0) {
        // Promoted to its own section. It does not become the open section, so a
        // following leaf still belongs to whichever separator is currently open.
        sections.push({
          id: menu.id,
          label: menu.name,
          icon: menu.icon,
          defaultOpen: true,
          items: children,
          ...(app ? { app } : {}),
        });
      }
      continue;
    }

    if (!current) {
      current = { id: "nav-leading", defaultOpen: true, items: [] };
      sections.push(current);
    }
    current.items.push(menu);
  }

  return sections.filter((section) => section.items.length > 0);
}
