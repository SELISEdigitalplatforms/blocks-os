import { describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";
import { FileTree } from "@/modules/logic/function-app/components/files-tab/file-tree";

const workspace = workspaceFixture({
  files: [
    { path: "functions/orders/create-order.ts", hash: "1", size: 1, status: "unchanged" },
    { path: "middleware/default.ts", hash: "2", size: 1, status: "added" },
    { path: "lib/index.ts", hash: "3", size: 1, status: "added" },
    { path: ".blocks/functions/create-order.json", hash: "4", size: 1, status: "unchanged" },
  ],
});

const renderTree = (onCreate = vi.fn().mockResolvedValue(true)) => {
  renderWithProviders(
    <MemoryRouter>
      <FileTree workspace={workspace} selected={null} onSelect={vi.fn()} onCreate={onCreate} onDiscardAll={vi.fn()} />
    </MemoryRouter>,
  );
  return onCreate;
};

describe("FileTree", () => {
  it("shows sub-folders and hides the settings files", () => {
    renderTree();
    expect(screen.getByText("orders/")).toBeVisible();
    expect(screen.getByText("create-order.ts")).toBeVisible();
    expect(screen.queryByText("create-order.json")).not.toBeInTheDocument();
  });

  it("adds a file inline with .ts fixed, in a new sub-folder", async () => {
    const onCreate = renderTree();
    fireEvent.click(screen.getByRole("button", { name: "New file in lib/" }));
    const input = screen.getByLabelText("New file name");
    fireEvent.change(input, { target: { value: "payments/stripe" } });
    fireEvent.keyDown(input, { key: "Enter" });

    await waitFor(() => expect(onCreate).toHaveBeenCalledWith("lib/payments/stripe.ts"));
  });

  it("an id that is already used shows the error inline and creates nothing", () => {
    const onCreate = renderTree();
    fireEvent.click(screen.getByRole("button", { name: "New file in functions/" }));
    const input = screen.getByLabelText("New file name");
    fireEvent.change(input, { target: { value: "create-order" } });
    fireEvent.keyDown(input, { key: "Enter" });

    expect(screen.getByText("Name already used — file names are ids and must be unique.")).toBeVisible();
    expect(onCreate).not.toHaveBeenCalled();
  });
});
