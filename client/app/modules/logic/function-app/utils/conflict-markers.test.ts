import { describe, expect, it } from "vitest";
import { conflictCount, hasConflictMarkers, MARKERS, parseConflicts, resolveAll, resolveEach, sideText } from "@/modules/logic/function-app/utils/conflict-markers";

const DISCOUNT = "  const discount = rates?.discount ?? 0;";

// The exact shape ThreeWayMerge.cs writes: yours, base, theirs.
const merged = [
  "export async function priceOf(items, ctx) {",
  "<<<<<<< yours",
  "  const vat = Number(ctx.config.VAT_RATE ?? 0.15);",
  "||||||| base",
  "  const vat = 0.15;",
  "=======",
  "  const vat = rates?.vat ?? 0.15;",
  DISCOUNT,
  ">>>>>>> theirs",
  "  return sum(items) * (1 + vat);",
  "}",
].join("\n");

describe("conflict markers", () => {
  const parts = parseConflicts(merged);

  it("reads each side of a block", () => {
    expect(sideText(parts, "yours")).toContain("ctx.config.VAT_RATE");
    expect(sideText(parts, "base")).toContain("const vat = 0.15;");
    expect(sideText(parts, "theirs")).toContain("discount");
    expect(conflictCount(merged)).toBe(1);
  });

  it("taking a side leaves no markers and keeps the lines around the block", () => {
    const theirs = resolveAll(parts, "theirs");
    expect(hasConflictMarkers(theirs)).toBe(false);
    expect(theirs.split("\n")).toEqual([
      "export async function priceOf(items, ctx) {",
      "  const vat = rates?.vat ?? 0.15;",
      DISCOUNT,
      "  return sum(items) * (1 + vat);",
      "}",
    ]);
  });

  it("take both puts yours first, then theirs", () => {
    const both = resolveAll(parts, "both").split("\n");
    expect(both.indexOf("  const vat = Number(ctx.config.VAT_RATE ?? 0.15);")).toBeLessThan(both.indexOf(DISCOUNT));
  });

  it("an unterminated block is kept as text, not dropped", () => {
    const broken = "a\n<<<<<<< yours\nb";
    expect(sideText(parseConflicts(broken), "theirs")).toBe(broken);
    expect(hasConflictMarkers(broken)).toBe(false);
  });

  it("ResolveEach_KeepsBlocksWithoutAChoice_WithTheirMarkers", () => {
    const block = (id: string) => [MARKERS.yours, `${id}1`, MARKERS.base, `${id}0`, MARKERS.split, `${id}2`, MARKERS.theirs];
    const two = parseConflicts([...block("a"), "x", ...block("b")].join("\n"));
    const result = resolveEach(two, { 0: "theirs" });
    expect(result.split("\n").slice(0, 2)).toEqual(["a2", "x"]);
    expect(conflictCount(result)).toBe(1);
    expect(conflictCount(resolveEach(two, { 0: "yours", 1: "both" }))).toBe(0);
  });
});
