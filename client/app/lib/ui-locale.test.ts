import { afterEach, describe, expect, it, vi } from "vitest";
import { format, formatDistanceToNow, formatDistanceToNowStrict } from "date-fns";
import { useAppSettingsStore } from "@seliseblocks/genesis-os";
import {
  formatUiDate,
  formatUiNumber,
  isEnglishUi,
  relativeTimeFromNow,
  uiDateLocale,
  type UiDateFormat,
} from "./ui-locale";

describe("uiDateLocale", () => {
  it("keeps the UK day-first locale for English", () => {
    expect(uiDateLocale("en")).toBe("en-GB");
    expect(uiDateLocale("en-US")).toBe("en-GB");
    expect(uiDateLocale(undefined)).toBe("en-GB");
  });

  it("uses the shown language's own locale for any other language", () => {
    expect(uiDateLocale("fr")).toBe("fr");
    expect(uiDateLocale("fa-IR")).toBe("fa-IR");
  });

  it("falls back to English for a code the browser does not know", () => {
    expect(uiDateLocale("not a locale")).toBe("en-GB");
  });
});

describe("relativeTimeFromNow", () => {
  afterEach(() => vi.useRealTimers());

  it("keeps the date-fns wording for English", () => {
    const date = new Date(Date.now() - 3 * 3600 * 1000);
    expect(relativeTimeFromNow(date, "en")).toBe(formatDistanceToNow(date, { addSuffix: true }));
  });

  it("uses Intl.RelativeTimeFormat for other languages", () => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date("2026-11-03T12:00:00Z"));
    const date = new Date("2026-11-03T09:00:00Z");
    expect(relativeTimeFromNow(date, "fr")).toBe(
      new Intl.RelativeTimeFormat("fr", { numeric: "auto" }).format(-3, "hour"),
    );
  });
});

// ── Issue 31: formatUiDate / formatUiNumber ──────────────────────────────────

const D = new Date("2026-03-02T14:05:09Z");

/** Each migrated call site: its spec, its original English expression, and its non-English Intl options. */
const SITES: {
  site: string;
  spec: UiDateFormat;
  original: (d: Date) => string;
  intl: Intl.DateTimeFormatOptions;
}[] = [
  {
    site: "oidc-card:494 / client-credentials-list:236",
    spec: { englishPattern: "dd MMM yyyy", intl: { day: "2-digit", month: "short", year: "numeric" } },
    original: (d) => format(d, "dd MMM yyyy"),
    intl: { day: "2-digit", month: "short", year: "numeric" },
  },
  {
    site: "client-credentials-list:86",
    spec: {
      englishPattern: "dd/MM/yyyy HH:mm",
      intl: { day: "2-digit", month: "2-digit", year: "numeric", hour: "2-digit", minute: "2-digit", hourCycle: "h23" },
    },
    original: (d) => format(d, "dd/MM/yyyy HH:mm"),
    intl: { day: "2-digit", month: "2-digit", year: "numeric", hour: "2-digit", minute: "2-digit", hourCycle: "h23" },
  },
  {
    site: "secret-detail:38",
    spec: {
      englishPattern: "dd MMM yyyy, HH:mm",
      intl: { day: "2-digit", month: "short", year: "numeric", hour: "2-digit", minute: "2-digit", hourCycle: "h23" },
    },
    original: (d) => format(d, "dd MMM yyyy, HH:mm"),
    intl: { day: "2-digit", month: "short", year: "numeric", hour: "2-digit", minute: "2-digit", hourCycle: "h23" },
  },
  {
    site: "request-traces-modal:74/75/80",
    spec: { englishPattern: "MMM d, yyyy", intl: { month: "short", day: "numeric", year: "numeric" } },
    original: (d) => format(d, "MMM d, yyyy"),
    intl: { month: "short", day: "numeric", year: "numeric" },
  },
  {
    site: "progress-bar:89",
    spec: { englishLocale: "en-US", intl: { hour: "2-digit", minute: "2-digit", hour12: false } },
    original: (d) => d.toLocaleTimeString("en-US", { hour: "2-digit", minute: "2-digit", hour12: false }),
    intl: { hour: "2-digit", minute: "2-digit", hour12: false },
  },
  {
    site: "progress-bar:97",
    spec: { englishLocale: "en-US", intl: { month: "short", day: "numeric", year: "numeric" } },
    original: (d) => d.toLocaleDateString("en-US", { month: "short", day: "numeric", year: "numeric" }),
    intl: { month: "short", day: "numeric", year: "numeric" },
  },
  {
    site: "response-time:308",
    spec: { englishLocale: "en-US", intl: { hour12: false, hour: "2-digit", minute: "2-digit" } },
    original: (d) => d.toLocaleTimeString("en-US", { hour12: false, hour: "2-digit", minute: "2-digit" }),
    intl: { hour12: false, hour: "2-digit", minute: "2-digit" },
  },
  {
    site: "response-time:91",
    spec: { englishLocale: undefined, englishIntl: {}, intl: { dateStyle: "short", timeStyle: "medium" } },
    original: (d) => d.toLocaleString(),
    intl: { dateStyle: "short", timeStyle: "medium" },
  },
  {
    site: "restored-logs-panel:60 (month part)",
    spec: { englishLocale: "en-US", intl: { month: "short", timeZone: "UTC" } },
    original: (d) => d.toLocaleString("en-US", { month: "short", timeZone: "UTC" }),
    intl: { month: "short", timeZone: "UTC" },
  },
  {
    site: "date-format.ts:15",
    spec: {
      englishLocale: undefined,
      intl: { month: "short", day: "numeric", year: "numeric", hour: "numeric", minute: "2-digit" },
    },
    original: (d) =>
      d.toLocaleString(undefined, { month: "short", day: "numeric", year: "numeric", hour: "numeric", minute: "2-digit" }),
    intl: { month: "short", day: "numeric", year: "numeric", hour: "numeric", minute: "2-digit" },
  },
  {
    site: "date-format.ts:30",
    spec: {
      englishLocale: undefined,
      intl: { month: "short", day: "numeric", year: "numeric", hour: "numeric", minute: "2-digit", second: "2-digit" },
    },
    original: (d) =>
      d.toLocaleString(undefined, {
        month: "short",
        day: "numeric",
        year: "numeric",
        hour: "numeric",
        minute: "2-digit",
        second: "2-digit",
      }),
    intl: { month: "short", day: "numeric", year: "numeric", hour: "numeric", minute: "2-digit", second: "2-digit" },
  },
  {
    site: "date-format.ts:47",
    spec: {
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
    },
    original: (d) =>
      d.toLocaleString("en-GB", {
        timeZone: "UTC",
        month: "short",
        day: "numeric",
        year: "numeric",
        hour: "2-digit",
        minute: "2-digit",
        second: "2-digit",
        hour12: false,
      }),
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
  },
  {
    site: "graph-log-formatters:27",
    spec: {
      englishPattern: "d MMM yyyy, HH:mm:ss",
      intl: { day: "numeric", month: "short", year: "numeric", hour: "2-digit", minute: "2-digit", second: "2-digit", hourCycle: "h23" },
    },
    original: (d) => format(d, "d MMM yyyy, HH:mm:ss"),
    intl: { day: "numeric", month: "short", year: "numeric", hour: "2-digit", minute: "2-digit", second: "2-digit", hourCycle: "h23" },
  },
  {
    site: "graph-log-formatters:43",
    spec: { englishPattern: "d MMM", intl: { day: "numeric", month: "short" } },
    original: (d) => format(d, "d MMM"),
    intl: { day: "numeric", month: "short" },
  },
  {
    site: "graph-log-formatters:54",
    spec: {
      englishPattern: "d MMM HH:mm",
      intl: { day: "numeric", month: "short", hour: "2-digit", minute: "2-digit", hourCycle: "h23" },
    },
    original: (d) => format(d, "d MMM HH:mm"),
    intl: { day: "numeric", month: "short", hour: "2-digit", minute: "2-digit", hourCycle: "h23" },
  },
  {
    site: "graph-log-formatters:57",
    spec: { englishPattern: "d MMM yyyy", intl: { day: "numeric", month: "short", year: "numeric" } },
    original: (d) => format(d, "d MMM yyyy"),
    intl: { day: "numeric", month: "short", year: "numeric" },
  },
];

describe("formatUiDate", () => {
  const dates = [D, new Date("2026-12-31T23:59:59Z"), new Date("2026-01-05T00:00:00Z")];

  it.each(SITES)("keeps $site byte-identical in English (C1)", ({ spec, original }) => {
    for (const date of dates) {
      expect(formatUiDate(date, spec, "en")).toBe(original(date));
      expect(formatUiDate(date, spec, "en-US")).toBe(original(date));
    }
  });

  it.each(SITES)("formats $site with the language's Intl locale (H6)", ({ spec, intl }) => {
    for (const code of ["fr", "de"]) {
      expect(formatUiDate(D, spec, code)).toBe(new Intl.DateTimeFormat(code, intl).format(D));
    }
  });

  it("formats like English for a code Intl does not support, without throwing (C2)", () => {
    const spec = SITES[2].spec;
    expect(formatUiDate(D, spec, "not a locale")).toBe(format(D, "dd MMM yyyy, HH:mm"));
  });

  it("gives the example output of the spec for a secret date", () => {
    const spec = SITES[2].spec;
    expect(formatUiDate(D, spec, "en")).toBe("02 Mar 2026, 14:05");
  });

  it("returns 'Invalid Date' on the Intl paths instead of throwing (C3)", () => {
    const invalid = new Date("nope");
    expect(formatUiDate(invalid, SITES[4].spec, "en")).toBe("Invalid Date");
    expect(formatUiDate(invalid, SITES[4].spec, "fr")).toBe("Invalid Date");
  });

  it("reads the current UI language by default", () => {
    useAppSettingsStore.getState().setSettings({ language: "de" });
    try {
      expect(formatUiDate(D, SITES[0].spec)).toBe(new Intl.DateTimeFormat("de", SITES[0].intl).format(D));
    } finally {
      useAppSettingsStore.getState().setSettings({ language: "en" });
    }
    expect(formatUiDate(D, SITES[0].spec)).toBe("02 Mar 2026");
  });
});

describe("formatUiNumber", () => {
  it("keeps US grouping in English (C1)", () => {
    expect(formatUiNumber(1234567, undefined, "en")).toBe((1234567).toLocaleString("en-US"));
    expect(formatUiNumber(1234567, undefined, "en")).toBe("1,234,567");
  });

  it("uses the language's number format otherwise (H7)", () => {
    expect(formatUiNumber(1234567, undefined, "de")).toBe(new Intl.NumberFormat("de").format(1234567));
    expect(formatUiNumber(1234567, undefined, "fr")).toBe(new Intl.NumberFormat("fr").format(1234567));
  });

  it("formats like English for an unsupported code (C2)", () => {
    expect(formatUiNumber(1234567, undefined, "not a locale")).toBe("1,234,567");
  });
});

describe("relativeTimeFromNow strict", () => {
  it("uses the strict date-fns wording in English", () => {
    const date = new Date(Date.now() - 3 * 3600 * 1000 - 60 * 1000);
    expect(relativeTimeFromNow(date, "en", { strict: true })).toBe(
      formatDistanceToNowStrict(date, { addSuffix: true }),
    );
  });

  it("uses Intl.RelativeTimeFormat in other languages", () => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date("2026-11-03T12:00:00Z"));
    try {
      expect(relativeTimeFromNow(new Date("2026-11-03T09:00:00Z"), "de", { strict: true })).toBe(
        new Intl.RelativeTimeFormat("de", { numeric: "auto" }).format(-3, "hour"),
      );
    } finally {
      vi.useRealTimers();
    }
  });
});

describe("isEnglishUi", () => {
  it("is true for English and unsupported codes, false otherwise", () => {
    expect(isEnglishUi("en")).toBe(true);
    expect(isEnglishUi("en-US")).toBe(true);
    expect(isEnglishUi("not a locale")).toBe(true);
    expect(isEnglishUi("fr")).toBe(false);
  });
});
