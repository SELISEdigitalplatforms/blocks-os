import { describe, expect, it } from "vitest";

import {
  findSpellingVariants,
  isSameTerm,
  spellingLayout,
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

describe("spellingLayout", () => {
  it.each([
    ["DELTAgroup", "DELTAgroup", [4, 5]],
    ["HTMLParser", "HTMLParser", [4, 5]],
    ["RegDocBlocks", "RegDocBlocks", [3, 6]],
    ["Reg Doc Blocks", "RegDocBlocks", [3, 6]],
    ["SELISE", "SELISE", []],
    ["Setup", "Setup", []],
  ])("lays out %s like the server", (value, compact, offsets) => {
    const layout = spellingLayout(value);
    expect(layout.compact).toBe(compact);
    expect([...layout.offsets].sort((a, b) => a - b)).toEqual(offsets);
  });

  it.each(["delta group", "DELTA-group", "Deltagroup"])(
    "finds DELTAgroup written as %s",
    (text) => {
      expect(findSpellingVariants(text, "DELTAgroup", "de-DE")).toEqual([
        { start: 0, length: text.length },
      ]);
    },
  );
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
