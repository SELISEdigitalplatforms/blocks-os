import { create } from "zustand";
import { createJSONStorage, persist } from "zustand/middleware";
import { withVisibleOrder } from "@/lib/nav/sidebar-layout";

/**
 * What is saved of the layout, on the server and in this browser's copy. The sidebar calls
 * favourites "Pinned"; the saved field keeps its first name so layouts already saved still load.
 */
export type SidebarLayout = {
  /** Pinned pages (`favoriteKey`), in the order listed. */
  favorites: string[];
  /** App block ids (their separators') in the person's order; empty means the default. */
  appOrder: string[];
};

type SidebarPreferences = SidebarLayout & {
  /**
   * Whose layout this browser's copy is (the IAM user's `sub`), so a copy left by someone who
   * signed out here is never taken for the next person's. Unset on copies from before the
   * layout was kept on the server.
   */
  owner?: string;
  /**
   * App blocks the person has folded to their heading. Kept in this browser only, like an open
   * accordion: it's how they left this screen, not part of the layout synced to the server.
   */
  collapsedApps: string[];
  toggleAppCollapsed: (appId: string) => void;
  /** Pinned folded to its heading; browser-only, like `collapsedApps`. */
  pinnedCollapsed: boolean;
  togglePinnedCollapsed: () => void;
  toggleFavorite: (key: string) => void;
  /** Puts the pins on screen in this order (after a drag); hidden ones keep their place. */
  reorderFavorites: (visible: string[]) => void;
  /** Puts the app blocks on screen in this order (after a drag). */
  reorderApps: (visible: string[]) => void;
  /** Puts the app blocks back in their default order. Favourites are kept. */
  resetOrder: () => void;
};

export const SIDEBAR_LAYOUT_PREFERENCE = "sidebar-layout";

const isStringList = (value: unknown): value is string[] =>
  Array.isArray(value) && value.every((entry) => typeof entry === "string");

/** The layout as the server keeps it. */
export const serializeLayout = ({ favorites, appOrder }: SidebarLayout) =>
  JSON.stringify({ favorites, appOrder });

/** A saved layout, or null when there's none or it isn't one (a newer shape, a bad write). */
export function parseLayout(saved: string | null): SidebarLayout | null {
  if (!saved) return null;
  try {
    const value: unknown = JSON.parse(saved);
    if (typeof value !== "object" || value === null) return null;
    const { favorites, appOrder } = value as Record<string, unknown>;
    return isStringList(favorites) && isStringList(appOrder) ? { favorites, appOrder } : null;
  } catch {
    return null;
  }
}

/**
 * The person's sidebar layout: their favourites and where each embedded app's block sits, the
 * same in every project. Kept on the blocks-os server per user (`useSidebarPreferencesSync`
 * loads and saves it); this browser's copy draws the sidebar at once and covers the server
 * being unreachable.
 */
export const useSidebarPreferences = create<SidebarPreferences>()(
  persist(
    (set) => ({
      favorites: [],
      appOrder: [],
      collapsedApps: [],
      pinnedCollapsed: false,
      togglePinnedCollapsed: () =>
        set(({ pinnedCollapsed }) => ({ pinnedCollapsed: !pinnedCollapsed })),
      toggleAppCollapsed: (appId) =>
        set(({ collapsedApps }) => ({
          collapsedApps: collapsedApps.includes(appId)
            ? collapsedApps.filter((entry) => entry !== appId)
            : [...collapsedApps, appId],
        })),
      toggleFavorite: (key) =>
        set(({ favorites }) => ({
          favorites: favorites.includes(key)
            ? favorites.filter((entry) => entry !== key)
            : [...favorites, key],
        })),
      reorderFavorites: (visible) =>
        set(({ favorites }) => ({ favorites: withVisibleOrder(favorites, visible) })),
      reorderApps: (visible) =>
        set(({ appOrder }) => ({ appOrder: withVisibleOrder(appOrder, visible) })),
      resetOrder: () => set({ appOrder: [] }),
    }),
    {
      name: "blocks-os-sidebar-layout",
      version: 1,
      storage: createJSONStorage(() => localStorage),
      partialize: ({ favorites, appOrder, owner, collapsedApps, pinnedCollapsed }) => ({
        favorites,
        appOrder,
        owner,
        collapsedApps,
        pinnedCollapsed,
      }),
    },
  ),
);
