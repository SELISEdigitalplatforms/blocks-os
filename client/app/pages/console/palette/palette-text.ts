import { consoleText } from "../console-text";

/** Translate structural group names without changing the identifiers used to merge rows. */
export function paletteText(text: string) {
  const key = `PALETTE_${text
    .toUpperCase()
    .replace(/[^A-Z0-9]+/g, "_")
    .replace(/^_|_$/g, "")}`;
  const translated = consoleText(key);
  return translated === key ? text : translated;
}
