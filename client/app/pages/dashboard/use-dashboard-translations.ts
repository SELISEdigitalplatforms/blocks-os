import { useT } from "@seliseblocks/genesis-os";
import type { TFunction } from "@seliseblocks/genesis-os/i18n";

/** The dashboard uses OS's live language preference and bundled English fallback. */
export function useDashboardTranslations() {
  return useT("os.dashboard");
}
export type DashboardTranslate = TFunction;
