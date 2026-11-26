import { useEffect, useState } from "react";
import { useAuthStore } from "@seliseblocks/genesis-os/store";
import {
  languageViewPreferenceKey,
  parseLanguageView,
  serializeLanguageView,
  useLanguageViewStore,
} from "@/modules/localization/store/use-language-view-store";
import { userPreferenceService } from "@/services/user-preference.service";

/** Clicks through several column toggles land as one save. */
export const SAVE_DELAY_MS = 500;

/**
 * Keeps the signed-in user's Localization table view (language columns, optional columns) for
 * one project on the blocks-os server, the same way the console keeps its sidebar layout.
 *
 * The cookie stays as this browser's copy: it draws the table at once and covers the server
 * being unreachable. On opening a project the saved view is loaded and wins over the cookie.
 * With nothing saved yet, a view the cookie already holds is uploaded once so nobody loses what
 * they had. After that, every change saves shortly after the last click. A failed load or save
 * leaves the cookie in charge, and the next change tries again.
 *
 * Returns true once the server's answer for this project is in (or there's nothing to wait
 * for), so the table only falls back to the project's default languages when nothing is saved.
 */
export function useLanguageViewPreferenceSync(tenantId: string): boolean {
  const userId = useAuthStore((state) => (state.isAuthenticated ? state.user?.sub : undefined));
  const scope = tenantId && userId ? `${String(userId)}::${tenantId}` : null;
  const [settledScope, setSettledScope] = useState<string | null>(null);

  useEffect(() => {
    if (!scope) return;
    const store = useLanguageViewStore;
    const key = languageViewPreferenceKey(tenantId);
    let cancelled = false;
    // What the server holds as far as we know; null until the first load settles.
    let synced: string | null = null;
    let pending: ReturnType<typeof setTimeout> | undefined;
    let pendingView: string | undefined;

    const isThisProject = () => store.getState().tenantId === tenantId;
    const current = () => serializeLanguageView(store.getState());
    const save = (view: string) =>
      userPreferenceService.save(key, view).then(
        () => {
          synced = view;
        },
        () => undefined,
      );

    const settle = () => {
      if (!cancelled) setSettledScope(scope);
    };

    userPreferenceService
      .get(key)
      .then(
        async (saved) => {
          if (cancelled) return;
          const view = parseLanguageView(saved);
          if (view) {
            synced = serializeLanguageView(view);
            if (isThisProject()) {
              store.setState({ ...view, isHydrated: true, hasStoredViewSettings: true });
            }
            return;
          }
          synced = "";
          // Nothing saved yet: keep what this browser already had for the project.
          const state = store.getState();
          if (isThisProject() && state.hasStoredViewSettings) await save(current());
        },
        () => {
          // Unreachable: keep the cookie's copy, and let the next change try a save.
          if (!cancelled) synced = "";
        },
      )
      .catch(() => undefined)
      .finally(settle);

    const unsubscribe = store.subscribe((state) => {
      if (synced === null || !isThisProject() || !state.hasStoredViewSettings) return;
      const view = current();
      clearTimeout(pending);
      pending = undefined;
      pendingView = undefined;
      if (view === synced) return;
      pendingView = view;
      pending = setTimeout(() => {
        pending = undefined;
        pendingView = undefined;
        void save(view);
      }, SAVE_DELAY_MS);
    });

    return () => {
      cancelled = true;
      unsubscribe();
      // Leaving (another project, sign-out, closing the page) mid-wait would drop the last
      // change; send it now.
      if (pending && pendingView !== undefined) {
        clearTimeout(pending);
        void save(pendingView);
      }
    };
  }, [scope, tenantId]);

  return !scope || settledScope === scope;
}
