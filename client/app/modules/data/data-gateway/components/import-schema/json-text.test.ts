import { describe, expect, it } from "vitest";
import {
  formatJson,
  isJsonContainer,
  MAX_JSON_DEPTH,
  parseJsonLossless,
} from "@/modules/data/data-gateway/components/import-schema/json-text";

describe("formatJson", () => {
  it("keeps big numbers, decodes \\u escapes and indents by two spaces (H15, example 7)", () => {
    expect(formatJson('{"n":12345678901234567890,"s":"caf\\u00e9"}')).toBe(
      '{\n  "n": 12345678901234567890,\n  "s": "café"\n}',
    );
  });

  it("keeps the received key order and every number's source text", () => {
    expect(formatJson('{"z":1.50,"a":-0.0e+3,"m":[1E2,0]}')).toBe(
      '{\n  "z": 1.50,\n  "a": -0.0e+3,\n  "m": [\n    1E2,\n    0\n  ]\n}',
    );
  });

  it("prints nested containers, empty ones compact, literals as they are", () => {
    expect(formatJson(' [ {"a":{},"b":[]} , true, false, null ] ')).toBe(
      '[\n  {\n    "a": {},\n    "b": []\n  },\n  true,\n  false,\n  null\n]',
    );
  });

  it("re-escapes only what JSON needs, so markup stays literal text (C18)", () => {
    expect(formatJson('["\\u003cscript\\u003e","a\\"b\\\\c\\nd"]')).toBe(
      '[\n  "<script>",\n  "a\\"b\\\\c\\nd"\n]',
    );
  });

  it("pretty-prints example 6's index value", () => {
    expect(
      formatJson(
        '{"fields":[{"direction":1,"fieldName":"email"}],"isUnique":true,"name":"email_1"}',
      ),
    ).toBe(
      '{\n  "fields": [\n    {\n      "direction": 1,\n      "fieldName": "email"\n    }\n  ],\n  "isUnique": true,\n  "name": "email_1"\n}',
    );
  });

  it.each([
    "",
    "plain text",
    "{",
    '{"a":1,}',
    '{"a" 1}',
    "[1 2]",
    '"unterminated',
    '"bad \\x escape"',
    "01",
    "-",
    "truex",
    "[1]]",
    '{"a":1}x',
    "{1:2}",
  ])("returns null for invalid JSON %j instead of throwing (C14)", (text) => {
    expect(formatJson(text)).toBeNull();
    expect(parseJsonLossless(text)).toBeNull();
    expect(isJsonContainer(text)).toBe(false);
  });

  it("formats nesting up to MAX_JSON_DEPTH and returns null beyond it, so printing never overflows", () => {
    const nested = (depth: number) => "[".repeat(depth) + "]".repeat(depth);
    expect(formatJson(nested(MAX_JSON_DEPTH))).not.toBeNull();
    expect(formatJson(nested(MAX_JSON_DEPTH + 1))).toBeNull();
    expect(formatJson(nested(200_000))).toBeNull();
    expect(
      formatJson(`[${nested(MAX_JSON_DEPTH - 1)},${nested(MAX_JSON_DEPTH - 1)}]`),
    ).not.toBeNull();
  });
});

describe("isJsonContainer", () => {
  it.each([
    ['{"a":1}', true],
    ["  [1, 2]\n", true],
    ["[]", true],
    ['"text"', false],
    ["42", false],
    ["true", false],
    ["Int", false],
    [null, false],
    [undefined, false],
  ])("%j -> %s", (text, expected) => {
    expect(isJsonContainer(text)).toBe(expected);
  });
});

describe("parseJsonLossless", () => {
  it("parses scalars with their source text", () => {
    expect(parseJsonLossless(" 3.10 ")).toEqual({ kind: "number", text: "3.10" });
    expect(parseJsonLossless('"x"')).toEqual({ kind: "string", value: "x" });
    expect(parseJsonLossless("null")).toEqual({ kind: "literal", text: "null" });
  });
});
