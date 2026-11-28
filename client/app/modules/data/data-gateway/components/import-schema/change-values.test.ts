import { describe, expect, it } from "vitest";
import {
  changeDiffTexts,
  compareJsonTexts,
  isDiffChange,
} from "@/modules/data/data-gateway/components/import-schema/change-values";
import type { ISchemaImportChange } from "@/modules/data/data-gateway/models/schema-import-export-notification";

const change = (overrides: Partial<ISchemaImportChange>): ISchemaImportChange => ({
  field: "field:x.type",
  label: "",
  kind: "changed",
  mine: "a",
  incoming: "b",
  ...overrides,
});

describe("isDiffChange", () => {
  it.each([
    ["a JSON array", { mine: '["draft","live"]', incoming: '["draft"]' }, true],
    ["a JSON object on one side", { mine: null, incoming: '{"a":1}' }, true],
    ["multi-line text", { mine: "one", incoming: "one\ntwo" }, true],
    ["a carriage return", { mine: "one\rtwo", incoming: "one" }, true],
    ["a short scalar", { mine: "Int", incoming: "Float" }, false],
    ["a JSON string scalar", { mine: '"a"', incoming: '"b"' }, false],
    ["malformed JSON on one line", { mine: "{oops", incoming: "[x" }, false],
    ["an added value", { kind: "added" as const, mine: null, incoming: '{"a":1}' }, false],
    ["a removed value", { kind: "removed" as const, mine: "a\nb", incoming: null }, false],
  ])("%s -> %s (H2, H4, C14)", (_, overrides, expected) => {
    expect(isDiffChange(change(overrides))).toBe(expected);
  });
});

describe("changeDiffTexts", () => {
  it("pretty-prints JSON sides as json (example 4)", () => {
    expect(changeDiffTexts('["draft","live"]', '["draft","live","archived"]')).toEqual({
      original: '[\n  "draft",\n  "live"\n]',
      modified: '[\n  "draft",\n  "live",\n  "archived"\n]',
      language: "json",
    });
  });

  it("keeps plain text as it is and shows a null side as null", () => {
    expect(changeDiffTexts(null, "one\ntwo")).toEqual({
      original: "null",
      modified: "one\ntwo",
      language: "plaintext",
    });
  });

  it("is json when one side is a container, keeping the other side's text", () => {
    expect(changeDiffTexts("plain\ntext", "[1]")).toEqual({
      original: "plain\ntext",
      modified: "[\n  1\n]",
      language: "json",
    });
  });
});

describe("compareJsonTexts", () => {
  it("pretty-prints both sides, keeping invalid text as received", () => {
    expect(compareJsonTexts('{"schema":{}}', "not json")).toEqual({
      original: '{\n  "schema": {}\n}',
      modified: "not json",
    });
  });
});
