import type { ILanguageConfig } from "@/modules/localization/models/language";

/** How much of an `.xlf` the dialog reads to find a `target-language` (spec #416 §6.4). */
export const XLF_DETECTION_BYTES = 64 * 1024;

/** The longest name the New module field takes after trimming, as the New module dialog. */
export const XLF_MODULE_NAME_MAX_LENGTH = 50;

/** The Module select's value for "New module…". */
export const XLF_NEW_MODULE = "__new_module__";

/** Whether a file name is an XLIFF file (`.xlf`, any case). */
export const isXlfFileName = (name: string | null | undefined): boolean =>
  !!name && name.toLowerCase().endsWith(".xlf");

/**
 * The one project language a code names: the exact code ignoring case, else the only language whose
 * code starts with `{code}-`. Null when none or more than one does.
 */
export const matchLanguageCode = (
  code: string | null | undefined,
  languages: readonly ILanguageConfig[],
): ILanguageConfig | null => {
  const wanted = code?.trim().toLowerCase();
  if (!wanted) return null;
  const exact = languages.filter((language) => language.languageCode.toLowerCase() === wanted);
  if (exact.length === 1) return exact[0];
  if (exact.length > 1) return null;
  const prefixed = languages.filter((language) =>
    language.languageCode.toLowerCase().startsWith(`${wanted}-`),
  );
  return prefixed.length === 1 ? prefixed[0] : null;
};

/** The code in `messages.{code}.xlf` or `{code}.xlf`, or null for any other name. */
export const fileNameLanguageCode = (fileName: string): string | null => {
  const name = fileName.trim();
  const match = /^(?:messages\.)?([^.]+)\.xlf$/i.exec(name);
  if (!match || match[1].toLowerCase() === "messages") return null;
  return match[1];
};

/** The first `target-language` of a `<file` element in the text, or null. */
export const targetLanguageOf = (text: string): string | null => {
  const match = /<(?:[\w-]+:)?file\b[^>]*?\btarget-language\s*=\s*(["'])([^"']*)\1/i.exec(text);
  return match ? match[2] : null;
};

/** Reads the start of the file as text; null when the browser cannot read it. */
const readStart = async (file: File): Promise<string | null> => {
  try {
    return await file.slice(0, XLF_DETECTION_BYTES).text();
  } catch {
    return null;
  }
};

/**
 * The project language an `.xlf` is in (spec #416 §6.4), from the first rule that names exactly one:
 * `messages.xlf` is the default language; then the code in the file name; then the first
 * `target-language` in the first 64 KiB. Null when no rule finds exactly one; the user then chooses.
 */
export const detectXlfLanguage = async (
  file: File,
  languages: readonly ILanguageConfig[],
): Promise<ILanguageConfig | null> => {
  if (languages.length === 0) return null;
  if (file.name.trim().toLowerCase() === "messages.xlf") {
    const defaults = languages.filter((language) => language.isDefault);
    if (defaults.length === 1) return defaults[0];
  }
  const fromName = matchLanguageCode(fileNameLanguageCode(file.name), languages);
  if (fromName) return fromName;
  const start = await readStart(file);
  return start ? matchLanguageCode(targetLanguageOf(start), languages) : null;
};

/** The module name rule of the New module dialog: 1 to 50 characters after trimming. */
export const isValidXlfModuleName = (name: string): boolean => {
  const trimmed = name.trim();
  return trimmed.length > 0 && trimmed.length <= XLF_MODULE_NAME_MAX_LENGTH;
};
