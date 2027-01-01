import { fireEvent, render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { Dialog } from "@/components/ui-kits/dialog/dialog";
import { ConfirmationModal } from "./confirmation-modal";

// A name of 61 letters: without `wrap-anywhere` it set the dialog's minimum width and pushed the
// text past the dialog's edge on a phone (os#640, spec of os#656 §6.4).
const LONG_NAME = "Ada Wolfeschlegelsteinhausenbergerdorffvoralternwarengewissenhaft";

const renderModal = (subtitle: string, handlers = { onConfirm: vi.fn(), onCancel: vi.fn() }) => {
  render(
    <Dialog open>
      <ConfirmationModal
        data={{
          dialogTitle: "Revoke access",
          dialogSubtitle: subtitle,
          confirmButton: "Revoke",
          cancelButton: "Cancel",
        }}
        {...handlers}
      />
    </Dialog>,
  );
  return handlers;
};

describe("ConfirmationModal", () => {
  it("shows the title, the text and both buttons, and confirms", () => {
    const { onConfirm } = renderModal("Are you sure you want to revoke access for Ada Lovelace?");
    expect(screen.getByRole("dialog", { name: "Revoke access" })).toBeTruthy();
    expect(
      screen.getByText("Are you sure you want to revoke access for Ada Lovelace?"),
    ).toBeTruthy();
    expect(screen.getByRole("button", { name: "Cancel" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Revoke" }));
    expect(onConfirm).toHaveBeenCalledTimes(1);
  });

  it("lets a long name in the text wrap at any letter, in full (os#640)", () => {
    const text = `Are you sure you want to revoke access for ${LONG_NAME}?`;
    renderModal(text);
    const description = screen.getByText(text);
    expect(description.className).toContain("wrap-anywhere");
    // With both classes on one element `wrap-break-word` wins and the text still overflows.
    expect(description.className).not.toContain("wrap-break-word");
    expect(description.className).not.toContain("break-words");
  });
});
