import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor, within } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { NuqsTestingAdapter } from "nuqs/adapters/testing";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, settingsFixture, workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";
import type { WorkspaceFileStatus } from "@/modules/logic/function-app/types/function-app.types";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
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
vi.mock("@monaco-editor/react", () => ({
  default: () => <div data-testid="monaco" />,
  DiffEditor: () => null,
  loader: { __getMonacoInstance: () => null, init: () => Object.assign(new Promise(() => undefined), { cancel: () => undefined }) },
}));

// The tool pages themselves are tested on their own; here only where a link lands matters.
vi.mock("@/modules/logic/function-app/components/runs-panel/runs-panel", () => ({ RunsPanel: () => <div>runs page</div> }));
vi.mock("@/modules/logic/function-app/components/app-log/app-log-panel", () => ({ AppLogPanel: () => <div>logs page</div> }));
vi.mock("@/modules/logic/function-app/components/events/events-panel", () => ({ EventsPanel: () => <div>events page</div> }));

import { useEventsUi } from "@/modules/logic/function-app/components/events/events-store";
import { useRunsUi } from "@/modules/logic/function-app/components/runs-panel/runs-store";
import { FunctionsPage } from "@/modules/logic/function-app/pages/functions-page/functions-page";

const FUNCTION_FILE = "functions/create-order.ts";
const SETTINGS_FILE = ".blocks/functions/create-order.json";

const files = (list: [string, WorkspaceFileStatus][]) => list.map(([path, status]) => ({ path, hash: path, size: 1, status }));

const renderPage = (search = "") =>
  renderWithProviders(
    <MemoryRouter>
      <NuqsTestingAdapter searchParams={search} hasMemory>
        <FunctionsPage />
      </NuqsTestingAdapter>
    </MemoryRouter>,
  );

describe("FunctionsPage", () => {
  beforeEach(() => {
    service.current = createServiceMock();
    service.current.getSettings.mockResolvedValue(settingsFixture());
    service.current.getFile.mockResolvedValue({ path: FUNCTION_FILE, hash: "h", content: "export default async function handler() {}" });
  });

  it("NoFunctionsYet_ShowsTheFirstFunctionState_NotTheEditor", async () => {
    service.current.getWorkspace.mockResolvedValue(workspaceFixture({ files: [] }));
    renderPage();
    expect(await screen.findByRole("button", { name: /New function/ })).toBeVisible();
    expect(screen.queryByRole("region", { name: "Code editor" })).toBeNull();
  });

  it("OpeningAFileFromTheExplorer_OpensItInATab_WithItsChangeMark", async () => {
    service.current.getWorkspace.mockResolvedValue(workspaceFixture({ files: files([[FUNCTION_FILE, "modified"], [SETTINGS_FILE, "unchanged"]]) }));
    renderPage();
    fireEvent.click(await screen.findByRole("button", { name: /create-order\.ts/ }));
    const tabs = await screen.findAllByRole("button", { name: /create-order\.ts/ });
    expect(tabs.length).toBeGreaterThan(1);
    expect(await screen.findByTestId("monaco")).toBeInTheDocument();
  });

  it("DeletingAFunction_AsksFirst_ThenDeletesItsSettingsFileToo", async () => {
    service.current.getWorkspace.mockResolvedValue(workspaceFixture({ files: files([[FUNCTION_FILE, "unchanged"], [SETTINGS_FILE, "unchanged"]]) }));
    service.current.deleteFile.mockResolvedValueOnce({ version: 6 }).mockResolvedValueOnce({ version: 7 });
    renderPage();
    const row = (await screen.findByRole("button", { name: /create-order\.ts/ })).parentElement as HTMLElement;
    fireEvent.click(within(row).getByRole("button", { name: "Delete" }));
    expect(service.current.deleteFile).not.toHaveBeenCalled();
    fireEvent.click(within(await screen.findByRole("dialog")).getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(service.current.deleteFile).toHaveBeenCalledTimes(2));
    expect(service.current.deleteFile).toHaveBeenNthCalledWith(1, FUNCTION_FILE, 5);
    expect(service.current.deleteFile).toHaveBeenNthCalledWith(2, SETTINGS_FILE, 6);
  });

  describe("links that opened the old bottom panel", () => {
    beforeEach(() => {
      service.current.getWorkspace.mockResolvedValue(workspaceFixture({ files: files([[FUNCTION_FILE, "unchanged"], [SETTINGS_FILE, "unchanged"]]) }));
      useEventsUi.setState({ filter: { status: "", functionId: "" } });
    });

    it("RunId_OpensTheRunsTab_OnThatRun", async () => {
      renderPage("?runId=req-1");
      expect(await screen.findByText("runs page")).toBeInTheDocument();
      expect(screen.getByRole("button", { name: "Close Runs" })).toBeInTheDocument();
      expect(useRunsUi.getState().selectedRequestId).toBe("req-1");
    });

    it("PanelLogs_OpensTheLogsTab", async () => {
      renderPage("?panel=logs");
      expect(await screen.findByText("logs page")).toBeInTheDocument();
    });

    it("PanelEventsFailed_OpensTheEventsTab_FilteredToFailed", async () => {
      renderPage("?panel=events&eventStatus=failed");
      expect(await screen.findByText("events page")).toBeInTheDocument();
      expect(useEventsUi.getState().filter.status).toBe("failed");
    });

    it("NoLink_OpensNoTool", async () => {
      renderPage();
      await screen.findByRole("region", { name: "Code editor" });
      expect(screen.queryByText(/runs page|logs page|events page/)).toBeNull();
    });
  });
});
