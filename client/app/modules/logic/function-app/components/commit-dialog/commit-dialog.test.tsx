import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, settingsFixture, workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));
vi.mock("@monaco-editor/react", () => ({ default: () => null, DiffEditor: () => null }));
vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  useScopedPath: () => (path: string) => `/app/p1/${path}`,
}));

import { CommitDialog } from "@/modules/logic/function-app/components/commit-dialog/commit-dialog";

const onOpenChange = vi.fn();

const MESSAGE = "Use VAT from config";

const renderDialog = () =>
  renderWithProviders(
    <MemoryRouter initialEntries={["/app/p1/functions"]}>
      <Routes>
        <Route path="/app/p1/functions" element={<CommitDialog open onOpenChange={onOpenChange} />} />
        <Route path="/app/p1/functions/-/merge" element={<p>merge view</p>} />
      </Routes>
    </MemoryRouter>,
  );

const commitWith = async (message: string) => {
  fireEvent.change(await screen.findByLabelText("Message"), { target: { value: message } });
  fireEvent.click(screen.getByRole("button", { name: "Commit 1 change" }));
};

describe("CommitDialog", () => {
  beforeEach(() => {
    onOpenChange.mockReset();
    service.current = createServiceMock();
    service.current.getSettings.mockResolvedValue(settingsFixture());
    service.current.getWorkspace.mockResolvedValue(
      workspaceFixture({ version: 5, files: [{ path: "lib/pricing.ts", hash: "1", size: 1, status: "modified" }] }),
    );
  });

  it("commits the working copy with its version", async () => {
    service.current.commit.mockResolvedValue({ committed: true, commit: { id: "e93b047aaa" }, conflicts: [], version: 6 });
    renderDialog();
    await commitWith(MESSAGE);

    await waitFor(() => expect(service.current.commit).toHaveBeenCalledWith(MESSAGE, 5));
    await waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false));
  });

  it("a commit with merge conflicts opens the merge view", async () => {
    service.current.commit.mockRejectedValue({ status: 409, errors: { committed: false, commit: null, conflicts: ["lib/pricing.ts"], version: 6 } });
    renderDialog();
    await commitWith(MESSAGE);

    expect(await screen.findByText("merge view")).toBeVisible();
  });

  it("a stale version reloads the workspace instead of committing blindly", async () => {
    service.current.commit.mockRejectedValue({ status: 409, errors: { code: "FN_CONFLICT", message: "reload" } });
    renderDialog();
    await commitWith("x");

    await waitFor(() => expect(service.current.getWorkspace.mock.calls.length).toBeGreaterThan(1));
    expect(onOpenChange).not.toHaveBeenCalledWith(false);
  });
});
