import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, settingsFixture, workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";
import type { IMiddlewareRow } from "@/modules/logic/function-app/hooks/use-app-model";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));
vi.mock("@/components/breadcrumb/breadcrumb", () => ({ default: () => null }));

import { MiddlewarePage } from "@/modules/logic/function-app/pages/middleware-page/middleware-page";
import { reorderedFiles } from "@/modules/logic/function-app/pages/middleware-list-page/middleware-list-page";

const MW_SETTINGS = ".blocks/middleware/check-plan.json";

const files = [
  { path: "functions/create-order.ts", content: "x" },
  { path: ".blocks/functions/create-order.json", content: JSON.stringify({ tags: ["orders"] }) },
  { path: "functions/nightly-report.ts", content: "y" },
  { path: ".blocks/functions/nightly-report.json", content: JSON.stringify({ triggers: ["schedule"] }) },
  { path: "middleware/check-plan.ts", content: "z" },
  { path: MW_SETTINGS, content: JSON.stringify({ order: 1, phases: ["before"] }) },
];

const renderPage = () =>
  renderWithProviders(
    <MemoryRouter initialEntries={["/app/p1/functions/-/middleware/check-plan"]}>
      <Routes>
        <Route path="/app/p1/functions/-/middleware/:name" element={<MiddlewarePage />} />
      </Routes>
    </MemoryRouter>,
  );

describe("MiddlewarePage", () => {
  beforeEach(() => {
    service.current = createServiceMock();
    service.current.getSettings.mockResolvedValue(settingsFixture());
    service.current.getWorkspace.mockResolvedValue(
      workspaceFixture({ version: 9, files: files.map((file) => ({ path: file.path, hash: file.path, size: 1, status: "unchanged" as const })) }),
    );
    service.current.getDiff.mockImplementation((_from?: string | null, to?: string | null) =>
      Promise.resolve(to ? files.map((file) => ({ path: file.path, status: "added", oldContent: null, newContent: file.content })) : []),
    );
  });

  it("the preview follows the rules as they are edited, before anything is saved", async () => {
    renderPage();
    expect(await screen.findByText("Applies to 2 of 2 functions")).toBeVisible();

    fireEvent.click(screen.getByRole("checkbox", { name: "HTTP" }));

    expect(await screen.findByText("Applies to 1 of 2 functions")).toBeVisible();
    expect(screen.getByText("Started another way")).toBeVisible();
    expect(service.current.saveFile).not.toHaveBeenCalled();
  });

  it("saves the rules in the build contract shape", async () => {
    service.current.saveFile.mockResolvedValue({ version: 10, hash: "h", findings: [] });
    renderPage();
    fireEvent.click(await screen.findByRole("checkbox", { name: "HTTP" }));
    fireEvent.click(screen.getByRole("button", { name: /save/i }));

    await waitFor(() => expect(service.current.saveFile).toHaveBeenCalled());
    const [path, content, version] = service.current.saveFile.mock.calls[0];
    expect([path, version]).toEqual([MW_SETTINGS, 9]);
    expect(JSON.parse(content)).toEqual({ order: 1, phases: ["before"], match: { triggers: ["http"] } });
  });
});

describe("reordering middleware", () => {
  const row = (name: string, order: number): IMiddlewareRow => ({ entry: { name, order, phases: ["before"] }, mark: null, deleted: false });

  it("moving one up writes new positions only to the files whose order changes", () => {
    const snapshot = new Map([
      [".blocks/middleware/a.json", '{"order":1,"phases":["before"]}'],
      [".blocks/middleware/b.json", '{"order":2,"phases":["after"],"match":{"tags":{"any":["x"]}}}'],
      [".blocks/middleware/c.json", '{"order":3,"phases":["before"]}'],
    ]);
    const changed = reorderedFiles([row("a", 1), row("b", 2), row("c", 3)], 1, -1, snapshot);
    expect(changed.map((file) => [file.path, JSON.parse(file.content)])).toEqual([
      [".blocks/middleware/b.json", { order: 1, phases: ["after"], match: { tags: { any: ["x"] } } }],
      [".blocks/middleware/a.json", { order: 2, phases: ["before"] }],
    ]);
  });
});
