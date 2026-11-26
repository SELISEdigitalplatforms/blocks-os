import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { ImportStatusChip } from "@/components/import-review";

describe("ImportStatusChip", () => {
  it.each([
    ["new", "New", "bg-blue-50"],
    ["same", "Same", "bg-secondary"],
    ["changed", "Changed", "bg-warning-100"],
    ["blocked", "Blocked", "bg-red-100"],
  ] as const)("shows %s as text on its color (H10)", (status, text, colorClass) => {
    render(<ImportStatusChip status={status} />);
    const chip = screen.getByTestId("import-status-chip");
    expect(chip).toHaveTextContent(text);
    expect(chip).toHaveClass(colorClass);
  });

  it("takes a screen's own label and keeps the status color", () => {
    render(<ImportStatusChip status="same" label="Unchanged" />);
    const chip = screen.getByTestId("import-status-chip");
    expect(chip).toHaveTextContent("Unchanged");
    expect(chip).toHaveClass("bg-secondary");
  });
});
