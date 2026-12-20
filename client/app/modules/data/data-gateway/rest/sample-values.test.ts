import { describe, expect, it } from "vitest";
import type { ShapeField } from "@/modules/data/data-gateway/rest/entity-shape";
import {
  SAMPLE_DATE_TIME,
  SAMPLE_TEXT,
  sampleValue,
} from "@/modules/data/data-gateway/rest/sample-values";

const shape = (type: string, extra: Partial<ShapeField> = {}): ShapeField => ({
  name: "F",
  type,
  isArray: false,
  isBase: false,
  ...extra,
});

describe("sampleValue", () => {
  it("keeps the REST playground's values when no record index is passed (C14)", () => {
    expect(sampleValue(shape("String"))).toBe(SAMPLE_TEXT);
    expect(sampleValue(shape("Int"))).toBe(1);
    expect(sampleValue(shape("Long"))).toBe(1);
    expect(sampleValue(shape("Float"))).toBe(1.5);
    expect(sampleValue(shape("Boolean"))).toBe(true);
    expect(sampleValue(shape("DateTime"))).toBe(SAMPLE_DATE_TIME);
    expect(sampleValue(shape("Enum", { enumValues: ["A", "B"] }))).toBe("A");
    expect(sampleValue(shape("Enum"))).toBe(SAMPLE_TEXT);
    expect(sampleValue(shape("GeoJson"))).toEqual({
      type: "Point",
      coordinates: [8.5417, 47.3769],
    });
    expect(sampleValue(shape("String", { isArray: true }))).toEqual([SAMPLE_TEXT]);
    expect(
      sampleValue(
        shape("Address", {
          children: [shape("Int", { name: "No" }), shape("String", { name: "City" })],
        }),
      ),
    ).toEqual({ No: 1, City: SAMPLE_TEXT });
  });

  it("gives each record index its own value (§6.6)", () => {
    const values = (field: ShapeField) => [sampleValue(field, 1), sampleValue(field, 2)];
    expect(values(shape("String"))).toEqual(["Sample text 1", "Sample text 2"]);
    expect(values(shape("Integer"))).toEqual([1, 2]);
    expect(values(shape("Float"))).toEqual([1.5, 2.5]);
    expect(values(shape("Boolean"))).toEqual([true, false]);
    expect(values(shape("DateTime"))).toEqual(["2026-11-03T10:00:00Z", "2026-11-04T10:00:00Z"]);
    expect(values(shape("GeoJson"))).toEqual([
      { type: "Point", coordinates: [8.5417, 47.3769] },
      { type: "Point", coordinates: [8.5427, 47.3769] },
    ]);
    expect(values(shape("Int", { isArray: true }))).toEqual([[1], [2]]);
    expect(values(shape("Dto", { children: [shape("String", { name: "S" })] }))).toEqual([
      { S: "Sample text 1" },
      { S: "Sample text 2" },
    ]);
  });

  it("takes the i-th enum value, wrapping, and the only value when there is one", () => {
    const enumOf = (values: string[]) => shape("Enum", { enumValues: values });
    expect([1, 2, 3].map((i) => sampleValue(enumOf(["A", "B"]), i))).toEqual(["A", "B", "A"]);
    expect([1, 2].map((i) => sampleValue(enumOf(["Only"]), i))).toEqual(["Only", "Only"]);
    expect(sampleValue(enumOf([]), 2)).toBe(SAMPLE_TEXT);
  });
});
