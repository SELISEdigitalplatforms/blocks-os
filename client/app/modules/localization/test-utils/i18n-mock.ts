import { tStatic, useT } from "@seliseblocks/genesis-os/i18n";

/**
 * Add to a `vi.mock("@seliseblocks/genesis-os", ...)` factory so components using `useT` keep working.
 * `getLanguageCode` is read by the date helpers in `@/lib/ui-locale`; English keeps their English output.
 */
export const i18nMock = { useT, tStatic, getLanguageCode: () => "en" };
