import { describe, expect, it } from "vitest";

import {
  findSpellingVariants,
  isSameTerm,
  spellingParts,
} from "@/modules/localization/utils/glossary-spelling";

describe("spellingParts", () => {
  it.each([
    ["RegDocBlocks", ["Reg", "Doc", "Blocks"]],
    ["Reg Doc Blocks", ["Reg", "Doc", "Blocks"]],
    ["Reg-Doc  Blocks", ["Reg", "Doc", "Blocks"]],
    ["HTMLParser", ["HTML", "Parser"]],
    ["Web3Auth", ["Web3", "Auth"]],
    ["SELISE", ["SELISE"]],
    ["Setup", ["Setup"]],
    ["regdocblocks", ["regdocblocks"]],
    ["  ", []],
  ])("splits %s like the server", (value, parts) => {
    expect(spellingParts(value)).toEqual(parts);
  });
});

describe("isSameTerm", () => {
  it.each([
    ["Reg Doc Blocks", true],
    ["RegDoc Blocks", true],
    ["regdocblocks", true],
    ["Reg-Doc-Blocks", true],
    ["RegDocBlock", false],
  ])("RegDocBlocks vs %s", (value, same) => {
    expect(isSameTerm("RegDocBlocks", value)).toBe(same);
  });
});

describe("findSpellingVariants", () => {
  it("finds other spellings at a word start, never the exact one", () => {
    const text = "RegDocBlocks, Reg Doc Blocks, regdoc-blocks, xRegDocBlocks";
    expect(
      findSpellingVariants(text, "RegDocBlocks", "de-DE").map(({ start, length }) =>
        text.slice(start, start + length),
      ),
    ).toEqual(["Reg Doc Blocks", "regdoc-blocks"]);
  });

  it("does not split inside a part", () => {
    expect(findSpellingVariants("Re gDoc Blocks", "RegDocBlocks", "de-DE")).toEqual([]);
  });
});
