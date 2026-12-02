import { describe, expect, it } from "vitest";
import { getTextDirection } from "./text-direction";

const RTL_LANGUAGES = [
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
];

const RTL_SCRIPTS = [
  "Arab",
  "Hebr",
  "Thaa",
  "Syrc",
  "Nkoo",
  "Adlm",
  "Rohg",
  "Mand",
  "Samr",
  "Yezi",
];

describe("getTextDirection", () => {
  it.each([
    ["ar-SA", "rtl"],
    ["he", "rtl"],
    ["az-Arab-IR", "rtl"],
    ["ur-Latn", "ltr"],
    ["de-DE", "ltr"],
    ["", "ltr"],
    ["x--", "ltr"],
    ["ar-u-nu-latn", "rtl"],
    ["arz", "rtl"],
    ["az-Latn", "ltr"],
  ] as const)("%s is %s", (code, expected) => {
    expect(getTextDirection(code)).toBe(expected);
  });

  it.each(RTL_LANGUAGES)("language %s without a script is rtl", (language) => {
    expect(getTextDirection(language)).toBe("rtl");
    expect(getTextDirection(`${language}-XX`)).toBe("rtl");
  });

  it.each(RTL_SCRIPTS)("script %s is rtl whatever the language", (script) => {
    expect(getTextDirection(`en-${script}`)).toBe("rtl");
    expect(getTextDirection(`en-${script.toLowerCase()}-US`)).toBe("rtl");
  });

  it("lets a left-to-right script override a right-to-left language", () => {
    expect(getTextDirection("ar-Latn")).toBe("ltr");
    expect(getTextDirection("fa-Cyrl-TJ")).toBe("ltr");
  });

  it("compares case-insensitively, trims, and accepts underscores", () => {
    expect(getTextDirection("  AR_sa ")).toBe("rtl");
    expect(getTextDirection("HE-il")).toBe("rtl");
    expect(getTextDirection("az_ARAB")).toBe("rtl");
  });

  it("only treats the subtag right after the language as a script", () => {
    // `Arab` in third position is not a script subtag.
    expect(getTextDirection("en-US-Arab")).toBe("ltr");
    // A region after the language does not change an rtl language.
    expect(getTextDirection("ur-PK")).toBe("rtl");
  });

  it("ignores extensions and private use after a singleton", () => {
    expect(getTextDirection("ar-u-nu-latn")).toBe("rtl");
    expect(getTextDirection("en-x-arab")).toBe("ltr");
    expect(getTextDirection("de-t-ar")).toBe("ltr");
  });

  it.each([null, undefined, "   ", "-", "--ar", "x-ar", "zz", "english", "123"])(
    "falls back to ltr for %j",
    (code) => {
      expect(getTextDirection(code as string | null | undefined)).toBe("ltr");
    },
  );

  it("never throws for unexpected input", () => {
    expect(() => getTextDirection(42 as unknown as string)).not.toThrow();
    expect(getTextDirection(42 as unknown as string)).toBe("ltr");
  });
});
