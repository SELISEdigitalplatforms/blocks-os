import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { ImportChangeRow } from "@/components/import-review";

describe("ImportChangeRow", () => {
  it("expands and collapses its detail, with the choice switch when one is offered", async () => {
    const onChange = vi.fn();
    render(
      <ImportChangeRow label="Runtime" value="incoming" onChange={onChange}>
        <p>detail</p>
      </ImportChangeRow>,
    );

    expect(screen.queryByText("detail")).not.toBeInTheDocument();
    expect(screen.getByRole("group", { name: "Use for Runtime" })).toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: "Show diff for Runtime" }));
    expect(screen.getByText("detail")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Hide diff for Runtime" })).toHaveAttribute(
      "aria-expanded",
      "true",
    );

    await userEvent.click(screen.getByRole("button", { name: "Mine" }));
    expect(onChange).toHaveBeenCalledWith("mine");

    await userEvent.click(screen.getByRole("button", { name: "Hide diff for Runtime" }));
    expect(screen.queryByText("detail")).not.toBeInTheDocument();
  });

  it("renders no switch without value and onChange (optional choice)", () => {
    render(
      <ImportChangeRow label="Index email_1">
        <p>detail</p>
      </ImportChangeRow>,
    );

    expect(screen.getByTestId("import-change-row")).toBeInTheDocument();
    expect(screen.queryByRole("group")).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Mine" })).not.toBeInTheDocument();
  });
});
