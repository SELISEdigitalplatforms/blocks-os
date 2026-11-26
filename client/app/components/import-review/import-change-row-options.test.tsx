import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it } from "vitest";
import { ImportChangeRow } from "@/components/import-review/import-change-row";

// The optional props the Data review uses (spec #132 A5); without them the row is unchanged (import-change-row.test.tsx).
describe("ImportChangeRow optional props", () => {
  it("starts open with defaultOpen and still toggles", async () => {
    const user = userEvent.setup();
    render(
      <ImportChangeRow label="Field status: enum values" defaultOpen>
        <p>diff</p>
      </ImportChangeRow>,
    );
    const toggle = screen.getByRole("button", { name: "Hide diff for Field status: enum values" });
    expect(toggle).toHaveAttribute("aria-expanded", "true");
    expect(screen.getByText("diff")).toBeInTheDocument();

    await user.click(toggle);
    expect(screen.queryByText("diff")).not.toBeInTheDocument();
    expect(
      screen.getByRole("button", { name: "Show diff for Field status: enum values" }),
    ).toHaveAttribute("aria-expanded", "false");
  });

  it("renders aside in the right slot when no choice is offered", () => {
    render(
      <ImportChangeRow label="description" aside={<span>Changed</span>}>
        <p>diff</p>
      </ImportChangeRow>,
    );
    expect(screen.getByText("Changed")).toBeInTheDocument();
    expect(screen.queryByRole("group", { name: "Use for description" })).not.toBeInTheDocument();
  });

  it("prefers the choice switch over aside", () => {
    render(
      <ImportChangeRow
        label="x"
        value="mine"
        onChange={() => undefined}
        aside={<span>Changed</span>}
      >
        <p>diff</p>
      </ImportChangeRow>,
    );
    expect(screen.queryByText("Changed")).not.toBeInTheDocument();
    expect(screen.getByRole("group", { name: "Use for x" })).toBeInTheDocument();
  });

  it("wraps a long label with wrapLabel and truncates it by default", () => {
    const { rerender } = render(
      <ImportChangeRow label="A long label" wrapLabel>
        <p>diff</p>
      </ImportChangeRow>,
    );
    expect(screen.getByText("A long label")).toHaveClass("min-w-0", "break-words");
    expect(screen.getByText("A long label")).not.toHaveClass("truncate");

    rerender(
      <ImportChangeRow label="A long label">
        <p>diff</p>
      </ImportChangeRow>,
    );
    expect(screen.getByText("A long label")).toHaveClass("truncate");
  });
});
