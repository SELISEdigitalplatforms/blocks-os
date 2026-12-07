import { fireEvent, render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import {
  ImportDropZone,
  ImportFileCard,
  ImportSecretChecklist,
  formatFileSize,
} from "@/components/import-review";

describe("ImportDropZone", () => {
  it("shows the generic texts when no title or label is given (H13)", () => {
    render(<ImportDropZone onBrowse={vi.fn()} onDropFiles={vi.fn()} />);

    const zone = screen.getByRole("button", { name: "Choose an export file, or drop it here" });
    expect(zone).toHaveAttribute("data-testid", "import-drop-zone");
    expect(within(zone).getByText("Drop an export file here")).toBeInTheDocument();
    expect(
      within(zone).getByText("or click to browse. Only .json export files can be imported."),
    ).toBeInTheDocument();
  });

  it("shows the given title and accessible name (H13)", () => {
    render(
      <ImportDropZone
        onBrowse={vi.fn()}
        onDropFiles={vi.fn()}
        title="Drop a proxy export here"
        ariaLabel="Choose a proxy export file, or drop it here"
      />,
    );

    const zone = screen.getByRole("button", {
      name: "Choose a proxy export file, or drop it here",
    });
    expect(within(zone).getByText("Drop a proxy export here")).toBeInTheDocument();
    expect(screen.queryByText("Drop an export file here")).toBeNull();
  });

  it("highlights while dragging and hands over dropped files", () => {
    const onDropFiles = vi.fn();
    render(<ImportDropZone onBrowse={vi.fn()} onDropFiles={onDropFiles} />);
    const zone = screen.getByTestId("import-drop-zone");
    const file = new File(["{}"], "a.json", { type: "application/json" });

    fireEvent.dragOver(zone, { dataTransfer: { files: [] } });
    expect(zone).toHaveAttribute("data-dragging", "true");
    expect(screen.getByText("Drop the file to import it")).toBeInTheDocument();
    fireEvent.dragLeave(zone);
    expect(zone).not.toHaveAttribute("data-dragging");

    fireEvent.drop(zone, { dataTransfer: { files: [file] } });
    expect(onDropFiles).toHaveBeenCalledWith([file]);
  });

  it("opens the picker on click, Enter and Space", async () => {
    const user = userEvent.setup();
    const onBrowse = vi.fn();
    render(<ImportDropZone onBrowse={onBrowse} onDropFiles={vi.fn()} />);
    const zone = screen.getByTestId("import-drop-zone");

    await user.click(zone);
    zone.focus();
    await user.keyboard("{Enter}");
    await user.keyboard(" ");
    await user.keyboard("a");
    expect(onBrowse).toHaveBeenCalledTimes(3);
  });

  it("does nothing while disabled", async () => {
    const user = userEvent.setup();
    const onBrowse = vi.fn();
    const onDropFiles = vi.fn();
    render(<ImportDropZone disabled onBrowse={onBrowse} onDropFiles={onDropFiles} />);
    const zone = screen.getByTestId("import-drop-zone");

    expect(zone).toHaveAttribute("aria-disabled", "true");
    expect(zone).toHaveAttribute("tabindex", "-1");
    expect(zone).toHaveClass("opacity-60");
    await user.click(zone);
    fireEvent.keyDown(zone, { key: "Enter" });
    fireEvent.dragOver(zone, { dataTransfer: { files: [] } });
    expect(zone).not.toHaveAttribute("data-dragging");
    fireEvent.drop(zone, { dataTransfer: { files: [new File(["{}"], "a.json")] } });
    expect(onBrowse).not.toHaveBeenCalled();
    expect(onDropFiles).not.toHaveBeenCalled();
  });
});

describe("formatFileSize", () => {
  it.each([
    [0, "0 B"],
    [1023, "1023 B"],
    [1024, "1.0 KB"],
    [1536, "1.5 KB"],
    [5 * 1024 * 1024, "5.0 MB"],
    [1024 * 1024 * 1.25, "1.3 MB"],
  ])("formats %d bytes as %s", (bytes, expected) => {
    expect(formatFileSize(bytes)).toBe(expected);
  });
});

describe("ImportFileCard", () => {
  it("shows the name and size, a checking spinner, and replace and remove buttons", async () => {
    const user = userEvent.setup();
    const onReplace = vi.fn();
    const onRemove = vi.fn();
    render(
      <ImportFileCard
        name="a.json"
        size={2048}
        checking
        onReplace={onReplace}
        onRemove={onRemove}
      />,
    );

    const card = screen.getByTestId("import-file-card");
    expect(within(card).getByText("a.json")).toBeInTheDocument();
    expect(within(card).getByText("2.0 KB · checking…")).toBeInTheDocument();
    expect(card.querySelector(".animate-spin")).not.toBeNull();

    await user.click(screen.getByRole("button", { name: "Replace" }));
    await user.click(screen.getByRole("button", { name: "Remove a.json" }));
    expect(onReplace).toHaveBeenCalledOnce();
    expect(onRemove).toHaveBeenCalledOnce();
  });

  it("disables both buttons", () => {
    render(
      <ImportFileCard name="a.json" size={10} disabled onReplace={vi.fn()} onRemove={vi.fn()} />,
    );

    expect(screen.getByRole("button", { name: "Replace" })).toBeDisabled();
    expect(screen.getByRole("button", { name: "Remove a.json" })).toBeDisabled();
    expect(screen.getByText("10 B")).toBeInTheDocument();
  });
});

describe("ImportSecretChecklist", () => {
  it("is hidden when there is nothing to check", () => {
    render(<ImportSecretChecklist missing={[]} duplicate={[]} />);

    expect(screen.queryByTestId("import-secret-checklist")).toBeNull();
  });

  it("lists missing, duplicate and unresolved secrets with what to do", () => {
    render(<ImportSecretChecklist missing={["a"]} duplicate={["b"]} unresolved={["c"]} />);

    const list = screen.getByTestId("import-secret-checklist");
    expect(within(list).getByText("Secrets to check")).toBeInTheDocument();
    const items = within(list)
      .getAllByRole("listitem")
      .map((li) => li.textContent);
    expect(items).toEqual([
      "a — not in this environment. Add a secret with this name in Blocks OS Secrets.",
      "b — more than one secret here has this name. Keep one so the right one is used.",
      "c — had no secret where the file was exported. Set it after the import.",
    ]);
  });

  it("shows the could-not-be-checked note on its own", () => {
    render(<ImportSecretChecklist missing={[]} duplicate={[]} unchecked />);

    const list = screen.getByTestId("import-secret-checklist");
    expect(
      within(list).getByText("Secrets could not be checked right now. You can still import."),
    ).toBeInTheDocument();
    expect(within(list).queryByRole("list")).toBeNull();
  });
});
