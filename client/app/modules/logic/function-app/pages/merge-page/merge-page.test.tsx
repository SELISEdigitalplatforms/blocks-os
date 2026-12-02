import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
const scm = vi.hoisted(() => ({ getConflict: vi.fn() }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));
vi.mock("@/modules/logic/function-app/components/scm/scm.service", () => ({ scmService: scm }));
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
const COMPLETE = "Complete merge";

const renderPage = () =>
  renderWithProviders(
    <MemoryRouter>
      <MergePage />
    </MemoryRouter>,
  );

describe("MergePage", () => {
  beforeEach(() => {
    service.current = createServiceMock();
    service.current.getWorkspace.mockResolvedValue(
      workspaceFixture({ version: 7, conflicts: [PATH], files: [{ path: PATH, hash: "m1", size: 1, status: "modified" }] }),
    );
    scm.getConflict.mockResolvedValue({ path: PATH, baseCommitId: null, theirsCommitId: null, base: "base", theirs: "theirs", yours: "mine", merged: MERGED });
  });

  it("CompleteMerge_StaysOff_WhileAConflictIsLeft", async () => {
    renderPage();
    expect(await screen.findByText("1 conflict left")).toBeVisible();
    expect(screen.getByRole("button", { name: COMPLETE })).toBeDisabled();
  });

  it("AcceptTheirs_ThenComplete_SavesTheFileWithoutMarkers", async () => {
    service.current.saveFile.mockResolvedValue({ version: 8, hash: "m2", findings: [] });
    renderPage();
    fireEvent.click(await screen.findByRole("button", { name: "Accept theirs" }));
    expect(screen.getByText("No conflict left")).toBeVisible();
    fireEvent.click(screen.getByRole("button", { name: COMPLETE }));

    await waitFor(() => expect(service.current.saveFile).toHaveBeenCalledWith(PATH, "a\ntheirs\nz", 7));
  });

  it("SaysSo_WhenNothingIsLeftToResolve", async () => {
    service.current.getWorkspace.mockResolvedValue(workspaceFixture({ conflicts: [] }));
    renderPage();
    expect(await screen.findByText("No conflicts left. You can commit now.")).toBeVisible();
  });
});
