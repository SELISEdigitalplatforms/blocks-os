import { formatUiDate, relativeTimeFromNow, type UiDateFormat } from "@/lib/ui-locale";

/** English keeps the browser locale used so far; other languages use their own locale with the same fields. */
const ABSOLUTE: UiDateFormat = {
  englishLocale: undefined,
  intl: { month: "short", day: "numeric", year: "numeric", hour: "numeric", minute: "2-digit" },
};
const ABSOLUTE_WITH_SECONDS: UiDateFormat = {
  englishLocale: undefined,
  intl: {
    month: "short",
    day: "numeric",
    year: "numeric",
    hour: "numeric",
    minute: "2-digit",
    second: "2-digit",
  },
};
/** UTC moment: UK English as before; the " UTC" suffix is kept in every language. */
const ABSOLUTE_UTC_WITH_SECONDS: UiDateFormat = {
  englishLocale: "en-GB",
  intl: {
    timeZone: "UTC",
    month: "short",
    day: "numeric",
    year: "numeric",
    hour: "2-digit",
    minute: "2-digit",
    second: "2-digit",
    hour12: false,
  },
};

export const formatRelative = (value?: string | null): string => {
  if (!value) return "—";
  try {
    return relativeTimeFromNow(new Date(value));
  } catch {
    return value;
  }
};

export const formatAbsolute = (value?: string | null): string => {
  if (!value) return "—";
  try {
    return formatUiDate(new Date(value), ABSOLUTE);
  } catch {
    return value;
  }
};

export const formatAbsoluteWithSeconds = (value?: string | null): string => {
  if (!value) return "—";
  try {
    return formatUiDate(new Date(value), ABSOLUTE_WITH_SECONDS);
  } catch {
    return value;
  }
};

export const formatAbsoluteUtcWithSeconds = (value?: string | null): string => {
  if (!value) return "—";
  try {
    return `${formatUiDate(new Date(value), ABSOLUTE_UTC_WITH_SECONDS)} UTC`;
  } catch {
    return value;
  }
};
