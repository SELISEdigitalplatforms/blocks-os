import { describe, expect, it } from "vitest";
import type { ILanguageConfig } from "@/modules/localization/models/language";
import {
  detectXlfLanguage,
  fileNameLanguageCode,
  isValidXlfModuleName,
  isXlfFileName,
  matchLanguageCode,
  targetLanguageOf,
  XLF_DETECTION_BYTES,
} from "./xlf-import";

// English codes only (#416): en-US is the default language.
const language = (languageCode: string, isDefault = false): ILanguageConfig => ({
  itemId: languageCode,
  languageName: `English ${languageCode}`,
  languageCode,
  isDefault,
});
const US = language("en-US", true);
const GB = language("en-GB");
const AU = language("en-AU");

const xlfFile = (name: string, body = "<xliff/>") =>
  new File([body], name, { type: "application/x-xliff+xml" });

describe("XLF file names", () => {
  it("knows an .xlf in any case and nothing else (H5)", () => {
    expect(isXlfFileName("messages.xlf")).toBe(true);
    expect(isXlfFileName("MESSAGES.XLF")).toBe(true);
    expect(isXlfFileName("messages.xliff")).toBe(false);
    expect(isXlfFileName("keys.json")).toBe(false);
    expect(isXlfFileName(undefined)).toBe(false);
  });

  it("reads the code of messages.{code}.xlf and {code}.xlf only (H6)", () => {
    expect(fileNameLanguageCode("messages.en-GB.xlf")).toBe("en-GB");
    expect(fileNameLanguageCode("en-AU.xlf")).toBe("en-AU");
    expect(fileNameLanguageCode("messages.xlf")).toBeNull();
    expect(fileNameLanguageCode("other.en-GB.xlf")).toBeNull();
    expect(fileNameLanguageCode("keys.json")).toBeNull();
  });

  it("finds the first target-language of a file element", () => {
    expect(
      targetLanguageOf(
        '<xliff><file source-language="en-US" target-language="en-GB"><body/></file></xliff>',
      ),
    ).toBe("en-GB");
    expect(targetLanguageOf("<xliff><x:file target-language='en-AU'></x:file></xliff>")).toBe(
      "en-AU",
    );
    expect(targetLanguageOf('<xliff><file source-language="en-US"></file></xliff>')).toBeNull();
  });
});

describe("matchLanguageCode", () => {
  it("matches the exact code ignoring case, else a unique prefix (H6)", () => {
    expect(matchLanguageCode("EN-gb", [US, GB])).toBe(GB);
    expect(matchLanguageCode("en", [US])).toBe(US);
  });

  it("matches nothing when the prefix names more than one language, or none", () => {
    expect(matchLanguageCode("en", [US, GB])).toBeNull();
    expect(matchLanguageCode("c1", [US, GB])).toBeNull();
    expect(matchLanguageCode("", [US])).toBeNull();
    expect(matchLanguageCode(null, [US])).toBeNull();
  });
});

describe("detectXlfLanguage (spec #416 §6.4)", () => {
  it("reads messages.xlf as the default language", async () => {
    await expect(detectXlfLanguage(xlfFile("messages.xlf"), [GB, US])).resolves.toBe(US);
  });

  it("takes the code in the file name before the file content", async () => {
    const file = xlfFile(
      "messages.en-GB.xlf",
      '<xliff><file target-language="en-AU"></file></xliff>',
    );
    await expect(detectXlfLanguage(file, [US, GB, AU])).resolves.toBe(GB);
  });

  it("falls back to the target-language in the first 64 KiB", async () => {
    const file = xlfFile("translations.xlf", '<xliff><file target-language="en-AU"/></xliff>');
    await expect(detectXlfLanguage(file, [US, GB, AU])).resolves.toBe(AU);
  });

  it("does not read past 64 KiB", async () => {
    const padding = " ".repeat(XLF_DETECTION_BYTES);
    const file = xlfFile("translations.xlf", `<xliff>${padding}<file target-language="en-AU"/>`);
    await expect(detectXlfLanguage(file, [US, AU])).resolves.toBeNull();
  });

  it("pre-selects nothing when a rule matches two languages or nothing matches", async () => {
    await expect(detectXlfLanguage(xlfFile("messages.en.xlf"), [US, GB])).resolves.toBeNull();
    await expect(detectXlfLanguage(xlfFile("unknownlang.xlf"), [US, GB])).resolves.toBeNull();
    await expect(detectXlfLanguage(xlfFile("messages.xlf"), [GB])).resolves.toBeNull();
    await expect(detectXlfLanguage(xlfFile("messages.xlf"), [])).resolves.toBeNull();
  });
});

describe("isValidXlfModuleName (H13)", () => {
  it("takes 1 to 50 characters after trimming, as the New module dialog", () => {
    expect(isValidXlfModuleName(" checkout ")).toBe(true);
    expect(isValidXlfModuleName("m".repeat(50))).toBe(true);
    expect(isValidXlfModuleName("   ")).toBe(false);
    expect(isValidXlfModuleName("m".repeat(51))).toBe(false);
  });
});
