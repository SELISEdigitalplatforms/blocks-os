import { beforeEach, describe, expect, it, vi } from "vitest";
import { screen, waitFor } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, settingsFixture, workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";
import type { EditorChunkStatus } from "@/modules/logic/function-app/utils/editor-chunk";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
const chunk = vi.hoisted(() => ({ status: "ready" as EditorChunkStatus }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));
// The Function BE and gateway call services: the same mock answers them.
vi.mock("@/modules/logic/function-app/services/function-be.service", () => ({
  get functionBeService() {
    return service.current;
  },
}));
vi.mock("@/modules/logic/function-app/services/function-call.service", () => ({
  get functionCallService() {
    return service.current;
  },
}));
vi.mock("@/modules/logic/function-app/utils/editor-chunk", () => ({ useEditorChunkStatus: () => chunk.status }));
vi.mock("@monaco-editor/react", () => ({
  default: () => <div data-testid="monaco" />,
  DiffEditor: () => null,
  loader: { __getMonacoInstance: () => null, init: () => Object.assign(new Promise(() => undefined), { cancel: () => undefined }) },
}));

import { FunctionsPage } from "@/modules/logic/function-app/pages/functions-page/functions-page";

const WITH_FILE = workspaceFixture({ files: [{ path: "functions/create-order.ts", hash: "h", size: 1, status: "unchanged" }] });
const NEVER = new Promise<never>(() => undefined);
const WORKBENCH = { name: "Code editor" };
const LOADING_FILES = "Loading files";

const renderPage = () =>
  renderWithProviders(
    <MemoryRouter>
      <FunctionsPage />
    </MemoryRouter>,
  );

describe("FunctionsPage first load", () => {
  beforeEach(() => {
    service.current = createServiceMock();
    service.current.getSettings.mockResolvedValue(settingsFixture());
    chunk.status = "ready";
  });

  it("FilesStillLoading_ShowsTheSkeleton_AndTheFilesStep_NotTheWorkbench", async () => {
    service.current.getWorkspace.mockReturnValue(NEVER);
    renderPage();
    const bar = await screen.findByRole("progressbar");
    expect(bar).toHaveAttribute("aria-valuenow", "25");
    expect(screen.getByRole("status")).toHaveTextContent(LOADING_FILES);
    expect(screen.getByRole("region", WORKBENCH)).toHaveAttribute("aria-busy", "true");
    expect(screen.queryByRole("navigation", { name: "Files" })).toBeNull();
  });

  it("FilesIn_EditorChunkLoading_KeepsTheSkeleton_OnTheEditorStep", async () => {
    chunk.status = "loading";
    service.current.getWorkspace.mockResolvedValue(WITH_FILE);
    renderPage();
    await waitFor(() => expect(screen.getByRole("progressbar")).toHaveAttribute("aria-valuenow", "70"));
    expect(screen.getByRole("status")).toHaveTextContent("Loading editor");
    expect(screen.getByRole("region", WORKBENCH)).toHaveAttribute("aria-busy", "true");
  });

  it("FilesAndEditorIn_ShowsTheWorkbench_AndAnnouncesReady_WithoutTheBar", async () => {
    service.current.getWorkspace.mockResolvedValue(WITH_FILE);
    renderPage();
    expect(await screen.findByRole("navigation", { name: "Files" })).toBeVisible();
    expect(screen.queryByRole("progressbar")).toBeNull();
    expect(screen.getByRole("status")).toHaveTextContent("Ready");
    expect(screen.getByRole("region", WORKBENCH)).not.toHaveAttribute("aria-busy");
  });

  it("LoadFails_ShowsTheError_NeverTheSkeletonOrTheBar", async () => {
    service.current.getWorkspace.mockRejectedValue(new Error("boom"));
    chunk.status = "loading";
    renderPage();
    expect(await screen.findByRole("button", { name: /Try again/ }, { timeout: 5000 })).toBeVisible();
    expect(screen.queryByRole("progressbar")).toBeNull();
    expect(screen.queryByRole("region", WORKBENCH)).toBeNull();
  });

  it("HeaderStatusLine_IsABone_UntilSettingsAndFilesArrive_ThenTheText", async () => {
    service.current.getSettings.mockReturnValue(NEVER);
    service.current.getWorkspace.mockResolvedValue(WITH_FILE);
    renderPage();
    await screen.findByRole("navigation", { name: "Files" });
    expect(screen.queryByText("Nothing deployed yet")).toBeNull();
    expect(document.querySelector('[aria-busy="true"]')).not.toBeNull();
  });
});
