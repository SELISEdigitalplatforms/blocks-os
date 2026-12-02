import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, settingsFixture, workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));
vi.mock("@monaco-editor/react", () => ({ default: () => null, DiffEditor: () => null }));

import { AppFunctionsPage } from "@/modules/logic/function-app/pages/app-functions-page/app-functions-page";

const CREATE_ORDER = "functions/create-order.ts";

const renderPage = () =>
  renderWithProviders(
    <MemoryRouter>
      <AppFunctionsPage />
    </MemoryRouter>,
  );

const withFunctions = () => {
  service.current.getWorkspace.mockResolvedValue(
    workspaceFixture({
      files: [
        { path: CREATE_ORDER, hash: "1", size: 1, status: "modified" },
        { path: "functions/get-order.ts", hash: "2", size: 1, status: "unchanged" },
      ],
    }),
  );
  service.current.getDiff.mockImplementation((from?: string | null, to?: string | null) =>
    Promise.resolve(
      to
        ? [
            { path: CREATE_ORDER, status: "added", oldContent: null, newContent: "a" },
            { path: "functions/get-order.ts", status: "added", oldContent: null, newContent: "b" },
          ]
        : [{ path: CREATE_ORDER, status: "modified", oldContent: "a", newContent: "a2" }],
    ),
  );
};

describe("AppFunctionsPage", () => {
  beforeEach(() => {
    service.current = createServiceMock();
    service.current.getSettings.mockResolvedValue(settingsFixture());
  });

  it("explains what a function is when the workspace has none", async () => {
    service.current.getWorkspace.mockResolvedValue(workspaceFixture({ baseCommitId: null, headCommitId: null }));
    renderPage();
    expect(await screen.findByText("No functions yet")).toBeVisible();
    expect(screen.getByText(/Nothing deployed yet/)).toBeVisible();
  });

  it("offers a retry when the workspace cannot be loaded", async () => {
    service.current.getWorkspace.mockRejectedValueOnce({ status: 500, errors: {} });
    renderPage();
    expect(await screen.findByText("Functions could not be loaded")).toBeVisible();

    withFunctions();
    fireEvent.click(screen.getByRole("button", { name: /retry/i }));
    expect(await screen.findByText("create-order")).toBeVisible();
  });

  it("lists the functions with their uncommitted mark and counts the changes", async () => {
    withFunctions();
    renderPage();
    expect(await screen.findByText("create-order")).toBeVisible();
    expect(screen.getByText("get-order")).toBeVisible();
    expect(screen.getAllByLabelText("Modified — not committed").length).toBeGreaterThan(0);
    expect(screen.getByRole("button", { name: "Commit (1)" })).toBeVisible();
  });
});
