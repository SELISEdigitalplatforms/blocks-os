import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor, within } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, settingsFixture, workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";
import type { IWorkspaceCommit } from "@/modules/logic/function-app/types/function-app.types";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
const scm = vi.hoisted(() => ({
  saveVersion: vi.fn(),
  discard: vi.fn(),
  getLatest: vi.fn(),
  restoreVersion: vi.fn(),
  getDiffSummary: vi.fn(),
  getDiff: vi.fn(),
  getConflict: vi.fn(),
}));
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
vi.mock("@/modules/logic/function-app/components/scm/scm.service", () => ({ scmService: scm }));

import { SourceControlView } from "@/modules/logic/function-app/components/scm/source-control-view";
import { useDeployDialog } from "@/modules/logic/function-app/components/deploy-dialog/deploy-store";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import { useScmStore } from "@/modules/logic/function-app/components/scm/scm-store";

const SAVE_VERSION = "Save version";
const PRICING = "lib/pricing.ts";
const CREATE_ORDER = "create-order.ts";

const version = (id: string, message: string): IWorkspaceCommit => ({
  id,
  parentId: null,
  mergeBaseId: null,
  authorId: "u1",
  authorEmail: "nadia@example.com",
  message,
  createdAt: new Date().toISOString(),
  fileCount: 2,
});

const changedCopy = (patch = {}) =>
  workspaceFixture({
    version: 5,
    files: [
      { path: "functions/orders/create-order.ts", hash: "h1", size: 1, status: "modified" },
      { path: PRICING, hash: "h2", size: 1, status: "added" },
    ],
    ...patch,
  });

const renderView = () =>
  renderWithProviders(
    <MemoryRouter>
      <SourceControlView />
    </MemoryRouter>,
  );

describe("SourceControlView", () => {
  beforeEach(() => {
    Object.values(scm).forEach((fn) => fn.mockReset());
    service.current = createServiceMock();
    service.current.getWorkspace.mockResolvedValue(changedCopy());
    service.current.getSettings.mockResolvedValue(settingsFixture());
    useDeployDialog.getState().close();
    useEditorStore.getState().reset();
    useScmStore.setState({ message: "", selectedVersion: null });
  });

  it("SaveVersion_SendsTheMessageWithTheDraftVersion", async () => {
    scm.saveVersion.mockResolvedValue({ committed: true, commit: version("c13", "x"), conflicts: [], version: 6 });
    renderView();
    expect(await screen.findByText(CREATE_ORDER)).toBeVisible();
    fireEvent.change(screen.getByLabelText("Describe your changes"), { target: { value: "Validate input" } });
    fireEvent.click(screen.getAllByRole("button", { name: SAVE_VERSION }).at(-1) as HTMLElement);

    await waitFor(() => expect(scm.saveVersion).toHaveBeenCalledWith("Validate input", 5));
    expect(service.current.deploy).not.toHaveBeenCalled();
  });

  it("SaveAndDeploy_DeployFailsAfterSave_OffersDeployAgain", async () => {
    scm.saveVersion.mockResolvedValue({ committed: true, commit: version("c13", "x"), conflicts: [], version: 6 });
    service.current.deploy.mockRejectedValue({ status: 503, errors: { message: "The deploy service is busy." } });
    renderView();
    await screen.findByText(CREATE_ORDER);
    fireEvent.click(screen.getByRole("button", { name: "More save options" }));
    fireEvent.click(screen.getByRole("menuitem", { name: "Save version and deploy" }));

    const alert = await screen.findByText("The version is saved, but the deploy did not start.");
    expect(within(alert.closest("[role=alert]") as HTMLElement).getByText("The deploy service is busy.")).toBeVisible();
    fireEvent.click(screen.getByRole("button", { name: "Deploy again" }));
    expect(useDeployDialog.getState().request).toEqual({ commitId: "c13", start: true });
  });

  it("DiscardAll_AsksFirst_ThenDiscardsEveryChange", async () => {
    scm.discard.mockResolvedValue({ version: 6 });
    renderView();
    await screen.findByText(CREATE_ORDER);
    fireEvent.click(screen.getAllByRole("button", { name: "Discard all changes" })[0]);
    const dialog = await screen.findByRole("dialog");
    expect(scm.discard).not.toHaveBeenCalled();
    fireEvent.click(within(dialog).getByRole("button", { name: "Discard changes" }));

    await waitFor(() => expect(scm.discard).toHaveBeenCalledWith(5, null));
  });

  it("GetLatest_WithConflicts_OpensTheMergeEditor", async () => {
    service.current.getWorkspace.mockResolvedValue(changedCopy({ behind: true, headCommitId: "c14" }));
    service.current.getCommit.mockResolvedValue(version("c14", "Newer"));
    scm.getLatest.mockResolvedValue({ version: 6, conflicts: [PRICING] });
    renderView();
    expect(await screen.findByText("nadia saved a newer version.")).toBeVisible();
    fireEvent.click(screen.getByRole("button", { name: "Get latest" }));

    await waitFor(() => expect(scm.getLatest).toHaveBeenCalledWith(5));
    await waitFor(() => expect(useEditorStore.getState().layout.groups[0].tabs.map((tab) => tab.id)).toContain(`merge:${PRICING}`));
  });

  it("Versions_ShowLiveAndPreviousLive", async () => {
    service.current.getHistory.mockResolvedValue({
      items: [version("c13", "Validate order input"), version("c12", "Add stripe webhook"), version("c11", "Reuse money helper")],
      totalCount: 13,
    });
    service.current.getSettings.mockResolvedValue(settingsFixture({ deployedCommitId: "c12", previousCommitId: "c11" }));
    renderView();

    const live = (await screen.findByText("Add stripe webhook")).closest("li") as HTMLElement;
    expect(await within(live).findByText("Live")).toBeVisible();
    const previous = screen.getByText("Reuse money helper").closest("li") as HTMLElement;
    expect(within(previous).getByText("Previous live")).toBeVisible();
    expect(screen.getByText("Live is v12")).toBeVisible();
  });
});
