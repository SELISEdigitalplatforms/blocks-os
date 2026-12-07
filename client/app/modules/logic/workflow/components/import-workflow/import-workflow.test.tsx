import { fireEvent, render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";

vi.mock("@/modules/logic/workflow/components/workflow-import-dialog", () => ({
  WorkflowImportDialog: ({ open }: { open: boolean }) =>
    open ? <div role="dialog">import dialog</div> : null,
}));

import { ImportWorkflow } from "@/modules/logic/workflow/components/import-workflow/import-workflow";

describe("ImportWorkflow", () => {
  it("renders an Import button and no dialog until it is clicked", () => {
    render(<ImportWorkflow />);
    expect(screen.getByRole("button", { name: /import/i })).toBeTruthy();
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  it("opens the import dialog", () => {
    render(<ImportWorkflow />);
    fireEvent.click(screen.getByRole("button", { name: /import/i }));
    expect(screen.getByRole("dialog")).toBeTruthy();
  });

  it("uses the given label", () => {
    render(<ImportWorkflow label="Import a file" hideLabelOnMobile={false} />);
    expect(screen.getByRole("button", { name: "Import a file" })).toBeTruthy();
  });
});
