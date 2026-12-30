import type { Menu } from "@/models/menu-models";

/** An entry the sidebar draws: it leaves disabled ones out. */
const isShownEntry = (menu: Menu) => menu.type === "menu" && !menu.disabled;

/**
 * The sidebar for a member (SPEC37 §4 "Sidebar in an environment"): an entry with a `feature` the
 * member does not hold is hidden, and so are groups left without entries and separators without
 * entries after them. Entries without a `feature` (Overview, AI Credits) always stay.
 */
export const menusForAccess = (menus: Menu[], holdsAny: (feature: string) => boolean): Menu[] => {
  const kept: Menu[] = [];
  for (const menu of menus) {
    if (menu.type !== "menu") {
      kept.push(menu);
      continue;
    }
    if (menu.feature && !holdsAny(menu.feature)) continue;
    if (menu.children?.length) {
      const children = menusForAccess(menu.children, holdsAny);
      if (!children.some(isShownEntry)) continue;
      kept.push({ ...menu, children });
      continue;
    }
    kept.push(menu);
  }
  return kept.filter((menu, index) => {
    if (menu.type !== "separator") return true;
    const following = kept.slice(index + 1);
    const nextMenu = following.findIndex(isShownEntry);
    const nextSeparator = following.findIndex((item) => item.type === "separator");
    return nextMenu !== -1 && (nextSeparator === -1 || nextMenu < nextSeparator);
  });
};

/** Every enabled leaf entry, depth first, in sidebar order. */
export const leafMenus = (menus: Menu[]): Array<Extract<Menu, { type: "menu" }>> =>
  menus.flatMap((menu) => {
    if (menu.type !== "menu" || menu.disabled) return [];
    return menu.children?.length ? leafMenus(menu.children) : [menu];
  });

/** The sidebar name of a feature, from the first entry that carries it. */
export const menuNameForFeature = (menus: Menu[], feature: string): string | null =>
  leafMenus(menus).find((menu) => menu.feature === feature)?.name ?? null;

/** `/app/secret-management/secret` → `/app/{itemId}/secret-management/secret`. */
export const scopedPath = (path: string, itemId: string) =>
  path.startsWith("/app/") ? `/app/${itemId}/${path.slice("/app/".length)}` : path;
