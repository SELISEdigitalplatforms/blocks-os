/**
 * The one namespace the data module needs before a page's chunk loads: the loading fallback's text. Small, so it
 * ships with the router; the page namespaces (`./index.ts`) load with the pages.
 */
import { registerTranslations } from "@seliseblocks/genesis-os/i18n";
import fallback from "./data.fallback.en.json";

export const FALLBACK_MODULE = "data.fallback";

registerTranslations(FALLBACK_MODULE, fallback);
