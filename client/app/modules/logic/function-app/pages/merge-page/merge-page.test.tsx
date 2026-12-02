import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));
vi.mock("@monaco-editor/react", () => ({
  default: ({ value, onChange }: { value: string; onChange: (value: string) => void }) => (
    <textarea aria-label="result" value={value} onChange={(event) => onChange(event.target.value)} />
  ),
  DiffEditor: () => null,
}));
vi.mock("@/components/breadcrumb/breadcrumb", () => ({ default: () => null }));

import { MergePage } from "@/modules/logic/function-app/pages/merge-page/merge-page";

const PATH = "lib/pricing.ts";
const MERGED = ["a", "<<<<<<< yours", "mine", "||||||| base", "base", "=======", "theirs", ">>>>>>> theirs", "z"].join("\n");

describe("MergePage", () => {
  beforeEach(() => {
    service.current = createServiceMock();
    service.current.getWorkspace.mockResolvedValue(
      workspaceFixture({ version: 7, conflicts: [PATH], files: [{ path: PATH, hash: "m1", size: 1, status: "modified" }] }),
    );
    service.current.getFile.mockResolvedValue({ path: PATH, hash: "m1", content: MERGED });
  });

  it("Mark resolved stays off while markers are left", async () => {
    renderWithProviders(
      <MemoryRouter>
        <MergePage />
      </MemoryRouter>,
    );
    expect(await screen.findByText("1 conflict left")).toBeVisible();
    expect(screen.getByRole("button", { name: "Mark resolved" })).toBeDisabled();
  });

  it("taking theirs and marking resolved saves the file without markers", async () => {
    service.current.saveFile.mockResolvedValue({ version: 8, hash: "m2", findings: [] });
    renderWithProviders(
      <MemoryRouter>
        <MergePage />
      </MemoryRouter>,
    );
    fireEvent.click(await screen.findByRole("button", { name: "Take theirs" }));
    expect(screen.getByText("No conflict markers left")).toBeVisible();
    fireEvent.click(screen.getByRole("button", { name: "Mark resolved" }));

    await waitFor(() => expect(service.current.saveFile).toHaveBeenCalledWith(PATH, "a\ntheirs\nz", 7));
  });

  it("says so when nothing is left to resolve", async () => {
    service.current.getWorkspace.mockResolvedValue(workspaceFixture({ conflicts: [] }));
    renderWithProviders(
      <MemoryRouter>
        <MergePage />
      </MemoryRouter>,
    );
    expect(await screen.findByText("No conflicts left. You can commit now.")).toBeVisible();
  });
});
