/**
 * Text direction of a language, from its BCP 47 code.
 *
 * Deterministic on purpose: `Intl.Locale` text info is not available in every
 * browser, and tests must give the same answer everywhere. A rare right-to-left
 * language missing from the list renders left-to-right until it is added.
 */
export type TextDirection = "ltr" | "rtl";

/** Scripts written right-to-left (ISO 15924, lower case). */
const RTL_SCRIPTS: ReadonlySet<string> = new Set([
  "arab",
  "hebr",
  "thaa",
  "syrc",
  "nkoo",
  "adlm",
  "rohg",
  "mand",
  "samr",
  "yezi",
]);

/** Languages written right-to-left when no script subtag is given (lower case). */
const RTL_LANGUAGES: ReadonlySet<string> = new Set([
  "ar",
  "arc",
  "ckb",
  "dv",
  "fa",
  "he",
  "iw",
  "khw",
  "ks",
  "lrc",
  "mzn",
  "nqo",
  "ps",
  "sd",
  "syr",
  "ug",
  "ur",
  "yi",
  "ji",
  "prs",
  "pnb",
  "azb",
  "bal",
  "skr",
  "glk",
  "sdh",
  "arz",
  "ary",
  "apc",
  "acm",
  "ajp",
  "aeb",
]);

const SCRIPT_SUBTAG = /^[a-z]{4}$/;

/**
 * `"rtl"` for a right-to-left language code (`ar-SA`, `he`, `az-Arab-IR`),
 * otherwise `"ltr"`. Empty, malformed or unknown codes give `"ltr"`. Never throws.
 */
export const getTextDirection = (languageCode: string | null | undefined): TextDirection => {
  if (typeof languageCode !== "string") return "ltr";
  const subtags = languageCode.trim().toLowerCase().split(/[-_]/);
  const language = subtags[0];
  if (!language || language.length === 1) return "ltr";

  // Only the subtag right after the language can be a script. A one-character
  // subtag (`u`, `x`, `t`, ...) starts an extension or private use, which is ignored.
  const candidate = subtags.at(1);
  if (candidate !== undefined && SCRIPT_SUBTAG.test(candidate)) {
    return RTL_SCRIPTS.has(candidate) ? "rtl" : "ltr";
  }

  return RTL_LANGUAGES.has(language) ? "rtl" : "ltr";
};
