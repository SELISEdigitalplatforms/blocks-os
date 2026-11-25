import { describe, expect, it } from "vitest";
import type {
  JsonFieldGroup,
  JsonFieldRow,
} from "@/modules/logic/workflow/components/node-inspector/form-builder/form-field.types";
import {
  buildJsonFieldsPayload,
  flattenRows,
  getPathValue,
  parseJsonFieldsPayload,
  setPathValue,
} from "@/modules/logic/workflow/components/node-inspector/form-builder/utils/json-fields-payload";

const rows: Array<JsonFieldRow | JsonFieldGroup> = [
  { key: "userId", kind: "text", defaultValue: "" },
  { group: "filter", rows: [{ key: "roles", kind: "list", defaultValue: [] }] },
  { key: "page", kind: "int", defaultValue: 0 },
  { key: "notifyUser", kind: "bool", defaultValue: true },
  { key: "mode", kind: "enum", defaultValue: "add", options: [{ value: "add", label: "Add" }] },
];

describe("json-fields payload", () => {
  it("builds every row at its default, groups nested, two-space indented", () => {
    expect(buildJsonFieldsPayload(rows, {})).toBe(
      [
        "{",
        '  "userId": "",',
        '  "filter": {',
        '    "roles": []',
        "  },",
        '  "page": 0,',
        '  "notifyUser": true,',
        '  "mode": "add"',
        "}",
      ].join("\n"),
    );
    expect(buildJsonFieldsPayload([], {})).toBe("{}");
  });

  it("writes fx values of list, int and bool rows as bare tokens, and text with braces quoted", () => {
    const text = buildJsonFieldsPayload(rows, {
      userId: '{{ $json.id }} "quoted" \\ {x}',
      filter: { roles: "{{ $json.roles }}" },
      page: " {{ $json.page }} ",
      notifyUser: "{{ $json.a }} and {{ $json.b }}",
    });
    expect(text).toContain('"roles": {{ $json.roles }}');
    expect(text).toContain('"page": {{ $json.page }}');
    // Not one whole expression: kept as a string, for IAM to reject.
    expect(text).toContain('"notifyUser": "{{ $json.a }} and {{ $json.b }}"');
    expect(parseJsonFieldsPayload(text)).toEqual({
      userId: '{{ $json.id }} "quoted" \\ {x}',
      filter: { roles: "{{ $json.roles }}" },
      page: "{{ $json.page }}",
      notifyUser: "{{ $json.a }} and {{ $json.b }}",
      mode: "add",
    });
  });

  it("round-trips list entries, including expressions and quotes", () => {
    const values = { filter: { roles: ["editor", '{{ $json.r }}', 'a "b"'] }, page: 3, notifyUser: false };
    const text = buildJsonFieldsPayload(rows, values);
    expect(text).toContain('"roles": [\n      "editor",\n      "{{ $json.r }}",\n      "a \\"b\\""\n    ]');
    expect(parseJsonFieldsPayload(text)).toMatchObject(values);
  });

  it("drops keys the rows don't know", () => {
    expect(parseJsonFieldsPayload(buildJsonFieldsPayload(rows, { extra: 1 }))).not.toHaveProperty("extra");
  });

  it("reads blank, broken or non-object text as {}", () => {
    for (const text of [undefined, null, 5, "", "  ", "[1]", '"x"', "{ broken", '{"a": {{ $json.x }} oops}']) {
      expect(parseJsonFieldsPayload(text)).toEqual({});
    }
  });

  it("reads a brace that is not an expression as JSON", () => {
    expect(parseJsonFieldsPayload('{"a": {"b": "}}{{"}}')).toEqual({ a: { b: "}}{{" } });
  });

  it("gets and sets values by path without changing the input", () => {
    const values = { filter: { roles: ["a"] }, page: 1 };
    const next = setPathValue(values, "filter.roles", ["b"]);
    expect(next).toEqual({ filter: { roles: ["b"] }, page: 1 });
    expect(values.filter.roles).toEqual(["a"]);
    expect(getPathValue(next, "filter.roles")).toEqual(["b"]);
    expect(getPathValue(next, "page.x")).toBeUndefined();
    expect(setPathValue({ filter: "x" }, "filter.roles", [])).toEqual({ filter: { roles: [] } });
  });

  it("flattens rows to their paths in display order", () => {
    expect(flattenRows(rows).map(({ path }) => path)).toEqual(["userId", "filter.roles", "page", "notifyUser", "mode"]);
  });
});
