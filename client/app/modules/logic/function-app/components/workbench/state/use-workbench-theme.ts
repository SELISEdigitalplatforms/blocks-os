import { useSyncExternalStore } from "react";
import { useWorkbenchPrefs } from "@/modules/logic/function-app/components/workbench/state/prefs-store";
import { effectiveTheme, themeById } from "@/modules/logic/function-app/components/workbench/state/themes";
import { useWorkbenchUi } from "@/modules/logic/function-app/components/workbench/state/ui-store";

const DARK_QUERY = "(prefers-color-scheme: dark)";

/** The computer's dark mode setting; false where the browser cannot tell (tests, old browsers). */
const darkQuery = () => (typeof globalThis.matchMedia === "function" ? globalThis.matchMedia(DARK_QUERY) : null);

const subscribe = (listener: () => void) => {
  const query = darkQuery();
  query?.addEventListener?.("change", listener);
  return () => query?.removeEventListener?.("change", listener);
};

const isDark = () => darkQuery()?.matches ?? false;

export const useSystemDark = () => useSyncExternalStore(subscribe, isDark, () => false);

/** The theme on screen: the one being previewed in the picker, else the chosen one (or the system's). */
export const useWorkbenchTheme = () => {
  const { theme, followSystem } = useWorkbenchPrefs((state) => state.prefs);
  const preview = useWorkbenchUi((state) => state.previewTheme);
  const systemDark = useSystemDark();
  const applied = effectiveTheme(theme, followSystem, systemDark);
  return { theme: themeById(preview ?? applied), applied, chosen: theme, followSystem };
};
