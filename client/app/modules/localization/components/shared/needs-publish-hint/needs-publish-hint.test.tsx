import "@/modules/localization/i18n";
import { act, fireEvent, render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it } from "vitest";
import { NeedsPublishHint, WithNeedsPublishHint } from "./needs-publish-hint";

const TOOLTIP =
  "Saved now, but apps see it only after you click Publish Changes on the Translations page.";

describe("components/shared/needs-publish-hint", () => {
  it("renders a focusable 'Needs publish' badge (H1)", () => {
    render(<NeedsPublishHint />);
    const hint = screen.getByText("Needs publish");
    expect(hint).toHaveAttribute("tabindex", "0");
    expect(hint).not.toHaveAttribute("aria-hidden");
    expect(hint.className).toContain("bg-warning-50");
    expect(hint.className).toContain("text-warning-800");
  });

  it("shows the tooltip on keyboard focus and closes it on Escape (H2)", async () => {
    const user = userEvent.setup();
    render(<NeedsPublishHint />);
    await user.tab();
    expect(screen.getByText("Needs publish")).toHaveFocus();
    expect((await screen.findAllByText(TOOLTIP)).length).toBeGreaterThan(0);

    await user.keyboard("{Escape}");
    await act(async () => {});
    expect(screen.queryByRole("tooltip")).not.toBeInTheDocument();
  });

  it("the menu variant fits a menu row: no border, not in the tab order, not part of the item's name", () => {
    render(
      <div role="menuitem" tabIndex={-1}>
        <span>Delete</span>
        <NeedsPublishHint variant="menu" />
      </div>,
    );
    const hint = screen.getByText("Needs publish");
    expect(hint).not.toHaveAttribute("tabindex");
    expect(hint).toHaveAttribute("aria-hidden", "true");
    expect(hint.className).toContain("border-0");
    expect(screen.getByRole("menuitem", { name: "Delete" })).toBeInTheDocument();
  });

  it("the menu variant still shows its tooltip on hover", async () => {
    render(<NeedsPublishHint variant="menu" />);
    fireEvent.pointerMove(screen.getByText("Needs publish"));
    fireEvent.focus(screen.getByText("Needs publish"));
    expect((await screen.findAllByText(TOOLTIP)).length).toBeGreaterThan(0);
  });

  it("puts the hint under a confirmation question, inside phrasing content", () => {
    const { container } = render(
      <p>
        <WithNeedsPublishHint>Delete this key?</WithNeedsPublishHint>
      </p>,
    );
    expect(screen.getByText("Delete this key?")).toBeInTheDocument();
    expect(screen.getByText("Needs publish")).toBeInTheDocument();
    // Only spans inside the <p>: valid nesting.
    expect(container.querySelector("p div")).toBeNull();
  });
});
