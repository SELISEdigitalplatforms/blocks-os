import { useEffect } from "react";
import { useAuthStore } from "@seliseblocks/genesis-os";
import {
  SIDEBAR_LAYOUT_PREFERENCE,
  parseLayout,
  serializeLayout,
  useSidebarPreferences,
} from "@/lib/sidebar-preferences";
import { userPreferenceService } from "@/services/user-preference.service";

/** Clicks through several moves land as one save. */
export const SAVE_DELAY_MS = 500;

const EMPTY_LAYOUT = serializeLayout({ favorites: [], appOrder: [] });

/**
 * Keeps the signed-in user's sidebar layout (favourites, app order) on the blocks-os server.
 *
 * On sign-in it loads the saved layout, which wins over this browser's copy. With nothing saved
 * yet, the copy is uploaded once if it's this user's or from before the layout was kept on the
 * server, so nobody loses what they had; a copy another user left is dropped instead. After
 * that, every change saves shortly after the last click. A failed load or save leaves the
 * browser's copy in charge, and the next change tries again.
 */
export function useSidebarPreferencesSync() {
  const userId = useAuthStore((state) => (state.isAuthenticated ? state.user?.sub : undefined));

  useEffect(() => {
    if (!userId) return;
    const user = String(userId);
    const store = useSidebarPreferences;
    let cancelled = false;
    // What the server holds as far as we know; null until the first load settles.
    let synced: string | null = null;
    let pending: ReturnType<typeof setTimeout> | undefined;

    const current = () => serializeLayout(store.getState());
    const save = (layout: string) =>
      userPreferenceService.save(SIDEBAR_LAYOUT_PREFERENCE, layout).then(
        () => {
          synced = layout;
        },
        () => undefined,
      );

    if (store.getState().owner && store.getState().owner !== user) {
      store.setState({ favorites: [], appOrder: [], collapsedApps: [], pinnedCollapsed: false });
    }
    store.setState({ owner: user });

    userPreferenceService
      .get(SIDEBAR_LAYOUT_PREFERENCE)
      .then(
        async (saved) => {
          if (cancelled) return;
          const layout = parseLayout(saved);
          if (layout) {
            store.setState(layout);
            synced = serializeLayout(layout);
            return;
          }
          const local = current();
          synced = EMPTY_LAYOUT;
          if (local !== EMPTY_LAYOUT) await save(local);
        },
        () => {
          // Unreachable: keep the browser's copy, and let the next change try a save.
          if (!cancelled) synced = EMPTY_LAYOUT;
        },
      )
      .catch(() => undefined);

    const unsubscribe = store.subscribe(() => {
      if (synced === null) return;
      const layout = current();
      clearTimeout(pending);
      if (layout === synced) return;
      pending = setTimeout(() => {
        pending = undefined;
        void save(layout);
      }, SAVE_DELAY_MS);
    });

    return () => {
      cancelled = true;
      unsubscribe();
      // Leaving (sign-out, a shell swap) mid-wait would drop the last change; send it now.
      if (pending) {
        clearTimeout(pending);
        void save(current());
      }
    };
  }, [userId]);
}
