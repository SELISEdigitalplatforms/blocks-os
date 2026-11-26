import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { ImportChoiceToggle } from "@/components/import-review";

describe("ImportChoiceToggle", () => {
  it("shows Mine and Incoming with the current one pressed, and reports a click", async () => {
    const onChange = vi.fn();
    render(<ImportChoiceToggle label="Runtime" value="mine" onChange={onChange} />);

    expect(screen.getByRole("group", { name: "Use for Runtime" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Mine" })).toHaveAttribute("aria-pressed", "true");
    expect(screen.getByRole("button", { name: "Incoming" })).toHaveAttribute(
      "aria-pressed",
      "false",
    );

    await userEvent.click(screen.getByRole("button", { name: "Incoming" }));
    expect(onChange).toHaveBeenCalledWith("incoming");
  });
});
