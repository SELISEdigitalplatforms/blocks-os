import { describe, expect, it } from "vitest";
import { DEFAULT_COLLECTION_NAME_PATTERN, toAtomicBatchAvailability } from "./data-gateway.model";

describe("DEFAULT_COLLECTION_NAME_PATTERN", () => {
  it("matches the backend's documented default pattern", () => {
    expect(DEFAULT_COLLECTION_NAME_PATTERN).toBe("sb_{SchemaName}s");
  });
});

describe("toAtomicBatchAvailability", () => {
  it.each(["available", "not_available", "unknown"])("keeps %s", (availability) => {
    expect(toAtomicBatchAvailability({ availability })).toBe(availability);
  });

  it.each([
    ["another value", { availability: "Available" }],
    ["a number", { availability: 1 }],
    ["no field", {}],
    ["null", null],
    ["undefined", undefined],
    ["text", "available"],
  ])("reads %s as unknown", (_label, response) => {
    expect(toAtomicBatchAvailability(response)).toBe("unknown");
  });
});
