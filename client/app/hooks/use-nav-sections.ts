import { useMemo } from "react";
import { type Menu, type MenuItem } from "@/models/menu-models";
import { type NavSection } from "@/models/nav-models";
import { groupMenus } from "@/lib/nav/group-menus";
import { useIsActiveMenu } from "./use-active-menu";

/**
 * Menus that belong to the project-overview shell rather than the project-scoped one.
 * The two shells share one menu list and select from it by route.
 */
const projectOverviewMenuIds = new Set([
  "environments",
  "people",
  "repositories",
  "settings",
  "subscription-usage",
]);

function parseBlockedMenu(): string[] {
  const blockedMenu = import.meta.env.BLOCKS_BLOCKED_MENU || "[]";
  try {
    return JSON.parse(blockedMenu) as string[];
  } catch (error) {
    console.error("Failed to parse BLOCKS_BLOCKED_MENU:", error);
    return [];
  }
}

function isItemVisible(
  item: MenuItem,
  isProjectOverviewRoute: boolean,
  blocked: string[],
): boolean {
  if (item.disabled) return false;
  if (!isProjectOverviewRoute && projectOverviewMenuIds.has(item.id))
    return false;
  if (isProjectOverviewRoute && !projectOverviewMenuIds.has(item.id))
    return false;
  return !blocked.includes(item.id);
}

/**
 * The app-side replacement for the vendored `useFilteredMenus`.
 *
 * It keeps that hook's three filters — `disabled`, the project-overview split, and
 * the `BLOCKS_BLOCKED_MENU` deployment switch — but drops its separator pruning,
 * which removed any separator whose predecessor was also a separator. That rule
 * existed for unlabelled dividers; with labelled groups it would eat section
 * headings. `groupMenus` drops empty sections instead, which is the same intent
 * expressed against the new shape.
 *
 * Two deliberate differences from the vendored behaviour:
 *   - children are filtered too, so a blocked or disabled child actually disappears
 *     (the vendored hook only ever filtered the top level);
 *   - the project-overview split is applied only at the top level, since nested
 *     items are never part of that split.
 */
export function useNavSections(menus: Menu[]): NavSection[] {
  const { isActivePath: isProjectOverviewRoute } =
    useIsActiveMenu("/app/project");

  return useMemo(() => {
    const blocked = parseBlockedMenu();

    const filtered = menus.reduce<Menu[]>((acc, menu) => {
      if (menu.type === "separator") {
        acc.push(menu);
        return acc;
      }
      if (!isItemVisible(menu, isProjectOverviewRoute, blocked)) return acc;

      if (menu.children !== undefined) {
        acc.push({
          ...menu,
          children: menu.children.filter(
            (child) =>
              child.type === "menu" && !child.disabled && !blocked.includes(child.id),
          ),
        });
        return acc;
      }

      acc.push(menu);
      return acc;
    }, []);

    return groupMenus(filtered);
  }, [menus, isProjectOverviewRoute]);
}
