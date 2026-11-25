import { describe, expect, it } from "vitest";
import {
  carrySelection,
  defaultSelection,
  toggleRow,
} from "@/modules/data/data-gateway/components/import-schema/selection";
import {
  exampleRows,
  previewRow,
} from "@/modules/data/data-gateway/components/import-schema/fixtures";

const sorted = (selection: ReadonlySet<string>) =>
  [...selection].sort((a, b) => a.localeCompare(b));

describe("import review selection (D18)", () => {
  it("ticks every non-blocked row by default (H4, C1)", () => {
    expect(sorted(defaultSelection(exampleRows()))).toEqual(["Customer", "Order", "Tag"]);
  });

  it("unticking a required row unticks the rows that require it (C6, example 2)", () => {
    const rows = exampleRows();
    const change = toggleRow(rows, defaultSelection(rows), "Customer", false);
    expect(sorted(change.selection)).toEqual(["Tag"]);
    expect(change.alsoChanged).toEqual(["Order"]);
  });

  it("ticking a row ticks what it requires, transitively (H5)", () => {
    const rows = [
      previewRow({ schemaName: "A", requires: ["B"] }),
      previewRow({ schemaName: "B", requires: ["C"] }),
      previewRow({ schemaName: "C" }),
      previewRow({ schemaName: "D" }),
    ];
    const change = toggleRow(rows, new Set(), "A", true);
    expect(sorted(change.selection)).toEqual(["A", "B", "C"]);
    expect(change.alsoChanged).toEqual(["B", "C"]);
  });

  it("unticking is transitive and touches only ticked rows", () => {
    const rows = [
      previewRow({ schemaName: "A", requires: ["B"] }),
      previewRow({ schemaName: "B", requires: ["C"] }),
      previewRow({ schemaName: "C" }),
    ];
    const change = toggleRow(rows, new Set(["B", "C"]), "C", false);
    expect(sorted(change.selection)).toEqual([]);
    expect(change.alsoChanged).toEqual(["B"]);
  });

  it("never changes a blocked row", () => {
    const rows = exampleRows();
    const selection = defaultSelection(rows);
    const change = toggleRow(rows, selection, "Old", true);
    expect(change.selection).toBe(selection);
    expect(change.alsoChanged).toEqual([]);
  });

  it("survives a cycle in requires", () => {
    const rows = [
      previewRow({ schemaName: "A", requires: ["B"] }),
      previewRow({ schemaName: "B", requires: ["A"] }),
    ];
    expect(sorted(toggleRow(rows, new Set(), "A", true).selection)).toEqual(["A", "B"]);
    expect(sorted(toggleRow(rows, new Set(["A", "B"]), "A", false).selection)).toEqual([]);
  });

  it("keeps ticks after a refresh where rows are still selectable, ticks new rows and adds requirements (example 3)", () => {
    const before = exampleRows();
    const previous = new Set(["Order", "Customer"]); // Tag unticked by the admin
    const after = [
      ...exampleRows().filter((row) => row.schemaName !== "Customer"),
      previewRow({ schemaName: "Customer", status: "blocked", reasonCode: "invalid" }),
      previewRow({ schemaName: "Fresh" }),
      previewRow({ schemaName: "Needs", requires: ["Tag"] }),
    ];
    expect(sorted(carrySelection(before, previous, after))).toEqual([
      "Fresh",
      "Needs",
      "Order",
      "Tag",
    ]);
  });
});
