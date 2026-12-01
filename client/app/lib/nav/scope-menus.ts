import { type Menu } from "@/models/menu-models";

/** Rewrites project-scoped menu paths and their children for the active item. */
export const withScopedItemId = (
  menus: Menu[],
  itemId: string,
  excludePrefixes: string[],
): Menu[] =>
  menus.map((menu) => {
    if (menu.type !== "menu") return menu;

    const isScoped =
      menu.path.startsWith("/app/") &&
      !excludePrefixes.some((prefix) => menu.path.startsWith(prefix));
    const path = isScoped ? menu.path.replace(/^\/app\//, `/app/${itemId}/`) : menu.path;
    const children = menu.children
      ? withScopedItemId(menu.children, itemId, excludePrefixes)
      : menu.children;

    return { ...menu, path, children };
  });
