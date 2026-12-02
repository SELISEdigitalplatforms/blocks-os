import { afterEach, describe, expect, it } from "vitest";
import { useAppSettingsStore } from "@seliseblocks/genesis-os";
import {
  formatRelative,
  formatAbsolute,
  formatAbsoluteWithSeconds,
  formatAbsoluteUtcWithSeconds,
} from "./date-format";

describe("formatRelative", () => {
  it("returns an em dash for nullish input", () => {
    expect(formatRelative()).toBe("—");
    expect(formatRelative(null)).toBe("—");
    expect(formatRelative("")).toBe("—");
  });

  it("returns a relative, suffixed string for a valid date", () => {
    const past = new Date(Date.now() - 60 * 60 * 1000).toISOString();
    expect(formatRelative(past)).toMatch(/ago/);
  });

  it("returns the raw value when the date cannot be formatted", () => {
    // date-fns throws on an invalid date, which is caught and the input returned.
    expect(formatRelative("not-a-real-date")).toBe("not-a-real-date");
  });
});

describe("formatAbsolute", () => {
  it("returns an em dash for nullish input", () => {
    expect(formatAbsolute(null)).toBe("—");
  });

  it("formats a valid ISO date into a human string containing the year", () => {
    expect(formatAbsolute("2026-03-09T14:03:00Z")).toContain("2026");
  });
});

describe("formatAbsoluteWithSeconds", () => {
  it("returns an em dash for nullish input", () => {
    expect(formatAbsoluteWithSeconds(undefined)).toBe("—");
  });

  it("formats a valid ISO date and includes the year", () => {
    expect(formatAbsoluteWithSeconds("2026-03-09T14:03:05Z")).toContain("2026");
  });
});

describe("formatAbsoluteUtcWithSeconds", () => {
  it("returns an em dash for nullish input", () => {
    expect(formatAbsoluteUtcWithSeconds(null)).toBe("—");
  });

  it("formats in UTC and appends a UTC suffix", () => {
    const out = formatAbsoluteUtcWithSeconds("2026-03-09T14:03:05Z");
    expect(out).toContain("UTC");
    expect(out).toContain("14:03:05");
  });
});

describe("date formats and the UI language (issue 31)", () => {
  const ISO = "2026-03-09T14:03:05Z";
  const setLanguage = (language: string) => useAppSettingsStore.getState().setSettings({ language });
  afterEach(() => setLanguage("en"));

  it("keeps today's English output byte for byte (C1)", () => {
    const date = new Date(ISO);
    expect(formatAbsolute(ISO)).toBe(
      date.toLocaleString(undefined, { month: "short", day: "numeric", year: "numeric", hour: "numeric", minute: "2-digit" }),
    );
    expect(formatAbsoluteUtcWithSeconds(ISO)).toBe(
      `${date.toLocaleString("en-GB", {
        timeZone: "UTC",
        month: "short",
        day: "numeric",
        year: "numeric",
        hour: "2-digit",
        minute: "2-digit",
        second: "2-digit",
        hour12: false,
      })} UTC`,
    );
  });

  it("formats in the UI language's locale and keeps the UTC suffix (H6)", () => {
    setLanguage("de");
    const date = new Date(ISO);
    expect(formatAbsolute(ISO)).toBe(
      new Intl.DateTimeFormat("de", {
        month: "short",
        day: "numeric",
        year: "numeric",
        hour: "numeric",
        minute: "2-digit",
      }).format(date),
    );
    expect(formatAbsoluteWithSeconds(ISO)).toContain("2026");
    const utc = formatAbsoluteUtcWithSeconds(ISO);
    expect(utc).toBe(
      `${new Intl.DateTimeFormat("de", {
        timeZone: "UTC",
        month: "short",
        day: "numeric",
        year: "numeric",
        hour: "2-digit",
        minute: "2-digit",
        second: "2-digit",
        hour12: false,
      }).format(date)} UTC`,
    );
    expect(utc).toContain("14:03:05");
  });
});
