import { act, fireEvent, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { DeleteRecordDialog } from "@/modules/data/data-gateway/components/schema-data/delete-record-dialog";

function setup(isDeleting = false, open = true) {
  const onCancel = vi.fn();
  const onConfirm = vi.fn();
  const onCloseAutoFocus = vi.fn();
  const view = render(
    <DeleteRecordDialog
      open={open}
      isDeleting={isDeleting}
      onCancel={onCancel}
      onConfirm={onConfirm}
      onCloseAutoFocus={onCloseAutoFocus}
    />,
  );
  return { onCancel, onConfirm, onCloseAutoFocus, view, user: userEvent.setup() };
}

describe("DeleteRecordDialog", () => {
  it("renders nothing while closed", () => {
    setup(false, false);
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
  });

  it("H9: titles the dialog and says the record is archived and can't be restored", () => {
    setup();
    const dialog = screen.getByRole("dialog", { name: "Delete this record?" });
    expect(dialog).toHaveAccessibleDescription(
      "The record is archived (soft-deleted) and leaves the list. It can't be restored from the console.",
    );
    expect(dialog).toHaveTextContent(/archived/);
    expect(dialog).toHaveTextContent(/can't be restored/);
  });

  it("Cancel calls onCancel and not onConfirm", async () => {
    const { user, onCancel, onConfirm } = setup();
    await user.click(screen.getByRole("button", { name: "Cancel" }));
    expect(onCancel).toHaveBeenCalledTimes(1);
    expect(onConfirm).not.toHaveBeenCalled();
  });

  it("H9: Delete calls onConfirm once", async () => {
    const { user, onCancel, onConfirm } = setup();
    await user.click(screen.getByRole("button", { name: "Delete" }));
    expect(onConfirm).toHaveBeenCalledTimes(1);
    expect(onCancel).not.toHaveBeenCalled();
  });

  it("C18: Esc cancels while not deleting", async () => {
    const { user, onCancel } = setup();
    await user.keyboard("{Escape}");
    expect(onCancel).toHaveBeenCalledTimes(1);
  });

  it("C13: while deleting, both buttons are disabled, Delete is busy and Esc does not cancel", async () => {
    const { user, onCancel, onConfirm } = setup(true);
    const cancel = screen.getByRole("button", { name: "Cancel" });
    const del = screen.getByRole("button", { name: "Delete" });
    expect(cancel).toBeDisabled();
    expect(del).toBeDisabled();
    expect(del).toHaveAttribute("aria-busy", "true");
    expect(del.querySelector(".animate-spin")).not.toBeNull();

    await user.click(del);
    await user.click(cancel);
    await user.keyboard("{Escape}");
    expect(onConfirm).not.toHaveBeenCalled();
    expect(onCancel).not.toHaveBeenCalled();
    expect(screen.getByRole("dialog")).toBeInTheDocument();
  });

  it("a click outside cancels while not deleting", async () => {
    const { onCancel } = setup();
    // The modal sets pointer-events: none on the page behind it, so dispatch the events directly once the dismiss
    // listener is registered (Radix adds it on the next tick and treats a primary-button press as outside on click).
    await act(() => new Promise((resolve) => setTimeout(resolve, 0)));
    fireEvent.pointerDown(document.body, { button: 0, pointerType: "mouse" });
    fireEvent.click(document.body);
    expect(onCancel).toHaveBeenCalledTimes(1);
  });

  it("C13: a click outside does not cancel while deleting", async () => {
    const { onCancel } = setup(true);
    await act(() => new Promise((resolve) => setTimeout(resolve, 0)));
    fireEvent.pointerDown(document.body, { button: 0, pointerType: "mouse" });
    fireEvent.click(document.body);
    expect(onCancel).not.toHaveBeenCalled();
    expect(screen.getByRole("dialog")).toBeInTheDocument();
  });

  it("C13: no spinner and no busy flag while not deleting", () => {
    setup();
    const del = screen.getByRole("button", { name: "Delete" });
    expect(del).toHaveAttribute("aria-busy", "false");
    expect(del.querySelector(".animate-spin")).toBeNull();
  });

  it("C18: calls onCloseAutoFocus when the dialog closes", async () => {
    const { view, onCloseAutoFocus, onCancel, onConfirm } = setup();
    view.rerender(
      <DeleteRecordDialog
        open={false}
        isDeleting={false}
        onCancel={onCancel}
        onConfirm={onConfirm}
        onCloseAutoFocus={onCloseAutoFocus}
      />,
    );
    await waitFor(() => expect(onCloseAutoFocus).toHaveBeenCalledTimes(1));
  });
});
