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
vi.mock("@monaco-editor/react", () => ({
  default: ({ value, onChange }: { value: string; onChange: (value: string) => void }) => (
    <textarea aria-label="code" value={value} onChange={(event) => onChange(event.target.value)} />
  ),
  DiffEditor: () => null,
}));
vi.mock("@/components/breadcrumb/breadcrumb", () => ({ default: () => null }));

import { AppFunctionDetailPage } from "@/modules/logic/function-app/pages/app-function-detail-page/app-function-detail-page";

const CODE = "functions/create-order.ts";
const SETTINGS = ".blocks/functions/create-order.json";

const renderPage = () =>
  renderWithProviders(
    <MemoryRouter initialEntries={["/app/p1/functions/create-order"]}>
      <Routes>
        <Route path="/app/p1/functions/:functionId" element={<AppFunctionDetailPage />} />
      </Routes>
    </MemoryRouter>,
  );

describe("AppFunctionDetailPage", () => {
  beforeEach(() => {
    service.current = createServiceMock();
    service.current.getSettings.mockResolvedValue(settingsFixture({ deployedCommitId: "c1aaaaaaaa" }));
    service.current.getWorkspace.mockResolvedValue(
      workspaceFixture({
        version: 5,
        files: [
          { path: CODE, hash: "h1", size: 1, status: "unchanged" },
          { path: SETTINGS, hash: "h2", size: 1, status: "unchanged" },
        ],
      }),
    );
    service.current.getDiff.mockImplementation((_from?: string | null, to?: string | null) =>
      Promise.resolve(
        to
          ? [
              { path: CODE, status: "added", oldContent: null, newContent: "export default async () => 1;" },
              { path: SETTINGS, status: "added", oldContent: null, newContent: '{"triggers":["http"]}' },
            ]
          : [],
      ),
    );
    service.current.getFile.mockResolvedValue({ path: CODE, hash: "h1", content: "export default async () => 1;" });
  });

  it("a stale save stops and shows the conflict banner with both choices", async () => {
    service.current.saveFile.mockRejectedValue({ status: 409, errors: { code: "FN_CONFLICT", message: "changed" } });
    renderPage();
    const editor = await screen.findByLabelText("code");
    fireEvent.change(editor, { target: { value: "export default async () => 2;" } });
    fireEvent.click(screen.getByRole("button", { name: /save/i }));

    expect(await screen.findByRole("button", { name: "Compare and merge" })).toBeVisible();
    expect(screen.getByRole("button", { name: "Reload theirs" })).toBeVisible();
  });

  it("a route set on the Trigger tab is saved as build-contract routes in the settings file", async () => {
    service.current.saveFile.mockResolvedValue({ version: 6, hash: "h3", findings: [] });
    renderPage();
    fireEvent.mouseDown(await screen.findByRole("tab", { name: "Trigger" }));
    fireEvent.change(await screen.findByLabelText("Route"), { target: { value: "orders" } });
    fireEvent.click(screen.getByRole("button", { name: /save/i }));

    await waitFor(() => expect(service.current.saveFile).toHaveBeenCalled());
    const [path, content, version] = service.current.saveFile.mock.calls[0];
    expect(path).toBe(SETTINGS);
    expect(version).toBe(5);
    expect(JSON.parse(content)).toEqual({ triggers: ["http"], routes: [{ method: "POST", path: "/orders" }] });
  });

  it("says so when the function is not in the workspace", async () => {
    service.current.getWorkspace.mockResolvedValue(workspaceFixture({ files: [] }));
    service.current.getDiff.mockResolvedValue([]);
    renderPage();
    expect(await screen.findByText("This function is not in the workspace.")).toBeVisible();
  });
});
