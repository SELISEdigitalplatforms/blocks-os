import { useEffect } from "react";
import { useLanguageCode } from "@seliseblocks/genesis-os";
import { getTextDirection } from "@/lib/text-direction";

/**
 * Sets `<html dir>` from the UI language. Always writes "ltr" or "rtl", never removes the attribute,
 * and skips the write when the value is already current. `lang` stays owned by genesis.
 */
export const applyDocumentDirection = (code: string | null | undefined): void => {
  if (typeof document === "undefined") return;
  const root = document.documentElement;
  if (!root) return;
  const dir = getTextDirection(code);
  if (root.getAttribute("dir") !== dir) root.setAttribute("dir", dir);
};

/** Keeps `<html dir>` in step with the UI language. Renders nothing. */
export const DocumentDirection = (): null => {
  const language = useLanguageCode();
  useEffect(() => applyDocumentDirection(language), [language]);
  return null;
};
