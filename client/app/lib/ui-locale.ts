import { format, formatDistanceToNow, formatDistanceToNowStrict } from "date-fns";
import { getLanguageCode } from "@seliseblocks/genesis-os";

const ENGLISH_DATE_LOCALE = "en-GB";

/**
 * Intl locale for dates in the shown language. English keeps the UK day-first order used so far; any other
 * language the project enables uses its own locale, and a code the browser does not know falls back to English.
 */
export const uiDateLocale = (code: string | undefined = getLanguageCode()): string => {
  if (!code || code.toLowerCase().startsWith("en")) return ENGLISH_DATE_LOCALE;
  try {
    return Intl.DateTimeFormat.supportedLocalesOf([code]).length > 0 ? code : ENGLISH_DATE_LOCALE;
  } catch {
    return ENGLISH_DATE_LOCALE;
  }
};

const RELATIVE_UNITS: [Intl.RelativeTimeFormatUnit, number][] = [
  ["year", 365 * 24 * 3600],
  ["month", 30 * 24 * 3600],
  ["week", 7 * 24 * 3600],
  ["day", 24 * 3600],
  ["hour", 3600],
  ["minute", 60],
  ["second", 1],
];

/**
 * "3 hours ago" / "in 2 days" in the shown language. English keeps the date-fns wording used so far; any other
 * language uses the browser's Intl.RelativeTimeFormat, so no per-language date-fns locale has to be bundled.
 * `strict` keeps date-fns' strict wording ("3 hours ago" rather than "about 3 hours ago") for English.
 */
export const relativeTimeFromNow = (
  date: Date,
  code: string | undefined = getLanguageCode(),
  opts?: { strict?: boolean },
): string => {
  const locale = uiDateLocale(code);
  if (locale === ENGLISH_DATE_LOCALE) {
    return opts?.strict
      ? formatDistanceToNowStrict(date, { addSuffix: true })
      : formatDistanceToNow(date, { addSuffix: true });
  }
  const seconds = Math.round((date.getTime() - Date.now()) / 1000);
  const [unit, size] = RELATIVE_UNITS.find(([, s]) => Math.abs(seconds) >= s) ?? ["second", 1];
  return new Intl.RelativeTimeFormat(locale, { numeric: "auto" }).format(
    Math.round(seconds / size),
    unit,
  );
};

/** Whether dates and numbers are shown the English way: English, or a code the browser does not know. */
export const isEnglishUi = (code: string | undefined = getLanguageCode()): boolean =>
  uiDateLocale(code) === ENGLISH_DATE_LOCALE;

/** How one call site formats a date. English output must equal what the site produced before. */
export interface UiDateFormat {
  /** Used for non-English languages. */
  intl: Intl.DateTimeFormatOptions;
  /** date-fns pattern used for English (keeps today's output). */
  englishPattern?: string;
  /** Intl locale used for English when there is no pattern; `undefined` = the browser locale. */
  englishLocale?: string | undefined;
  /** Options used on the English Intl path; defaults to `intl`. */
  englishIntl?: Intl.DateTimeFormatOptions;
}

const dateFormats = new Map<string, Intl.DateTimeFormat>();

const dateFormatFor = (locale: string, options: Intl.DateTimeFormatOptions): Intl.DateTimeFormat => {
  const key = `${locale}|${JSON.stringify(options)}`;
  let formatter = dateFormats.get(key);
  if (!formatter) {
    formatter = new Intl.DateTimeFormat(locale, options);
    dateFormats.set(key, formatter);
  }
  return formatter;
};

/**
 * A date in the shown language. English keeps each call site's previous output byte for byte (its date-fns
 * pattern, or `toLocaleString` with its previous locale and options); other languages use their own Intl locale.
 * Call sites handle missing or invalid dates themselves, as before; an invalid date that still reaches the Intl
 * path gives "Invalid Date", as `toLocaleString` does, instead of throwing.
 */
export const formatUiDate = (
  date: Date,
  spec: UiDateFormat,
  code: string | undefined = getLanguageCode(),
): string => {
  const locale = uiDateLocale(code);
  if (locale === ENGLISH_DATE_LOCALE) {
    if (spec.englishPattern) return format(date, spec.englishPattern);
    return date.toLocaleString(spec.englishLocale, spec.englishIntl ?? spec.intl);
  }
  if (Number.isNaN(date.getTime())) return String(date);
  return dateFormatFor(locale, spec.intl).format(date);
};

/** A number in the shown language. English keeps `toLocaleString(englishLocale)` (US grouping by default). */
export const formatUiNumber = (
  value: number,
  options?: Intl.NumberFormatOptions,
  code: string | undefined = getLanguageCode(),
  englishLocale = "en-US",
): string => {
  const locale = uiDateLocale(code);
  if (locale === ENGLISH_DATE_LOCALE) return value.toLocaleString(englishLocale, options);
  return new Intl.NumberFormat(locale, options).format(value);
};
