import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { act, cleanup } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, settingsFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";
import type { IDeployEntry } from "@/modules/logic/function-app/types/function-app.types";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
const toasts = vi.hoisted(() => ({ toast: vi.fn() }));
vi.mock("@/hooks/use-toast", () => toasts);
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));
vi.mock("@/modules/logic/function-app/services/function-be.service", () => ({
  get functionBeService() {
    return service.current;
  },
}));

import { DeployWatcher } from "@/modules/logic/function-app/components/deploy-dialog/deploy-watcher";
import { useDeployDialog } from "@/modules/logic/function-app/components/deploy-dialog/deploy-store";

const C13 = "c13aaaaaaa";

const entry = (patch: Partial<IDeployEntry>): IDeployEntry => ({
  deployId: "d1",
  tenantId: "t1",
  kind: "deploy",
  commitId: C13,
  buildId: "b1",
  requestedBy: null,
  requestedAt: "2026-12-10T10:00:00Z",
  status: "running",
  stage: "building",
  errorCode: null,
  finishedAt: null,
  ...patch,
});

const answer = (item: IDeployEntry) => service.current.getDeploys.mockResolvedValue({ items: [item], totalCount: 1 });
const tick = (ms: number) => act(() => vi.advanceTimersByTimeAsync(ms));
const showDialog = () => act(() => useDeployDialog.getState().open({ deployId: "d1" }));

describe("DeployWatcher", () => {
  beforeEach(() => {
    vi.useFakeTimers({ shouldAdvanceTime: false });
    sessionStorage.clear();
    useDeployDialog.getState().close();
    toasts.toast.mockReset();
    service.current = createServiceMock();
    service.current.getSettings.mockResolvedValue(settingsFixture());
    service.current.getHistory.mockResolvedValue({ items: [], totalCount: 0 });
    service.current.recordLive.mockResolvedValue(settingsFixture());
    service.current.getDeploy.mockResolvedValue(null);
  });

  afterEach(() => {
    cleanup();
    vi.useRealTimers();
  });

  it("DialogClosed_DeploySucceeds_OneSuccessToastWithViewThatOpensTheDeploy", async () => {
    answer(entry({}));
    renderWithProviders(<DeployWatcher />);
    await tick(100);
    expect(toasts.toast).not.toHaveBeenCalled();

    answer(entry({ status: "succeeded", stage: "done" }));
    await tick(5_500);
    await tick(5_500);

    expect(toasts.toast).toHaveBeenCalledTimes(1);
    const shown = toasts.toast.mock.calls[0][0];
    expect(shown.variant).toBe("success");
    expect(shown.title).toContain("Deploy finished");
    expect(shown.action.props.children).toBe("View");
    expect(service.current.getDeployLockfile).toHaveBeenCalledWith("d1");

    shown.action.props.onClick();
    expect(useDeployDialog.getState().request).toEqual({ deployId: "d1", commitId: C13 });
  });

  it("DialogClosed_DeployFails_OneErrorToastWithSeeDetailsThatReopensTheDialog", async () => {
    answer(entry({}));
    renderWithProviders(<DeployWatcher />);
    await tick(100);
    service.current.getDeploy.mockResolvedValue({
      deployId: "d1",
      status: "failed",
      error: { code: "FN_BUILD_TYPE", message: "Type check failed.", fix: "fix it" },
      warnings: [],
    });
    answer(entry({ status: "failed", stage: "done", errorCode: "FN_BUILD_TYPE" }));
    await tick(5_500);
    await tick(5_500);

    expect(toasts.toast).toHaveBeenCalledTimes(1);
    const shown = toasts.toast.mock.calls[0][0];
    expect(shown.variant).toBe("destructive");
    expect(shown.description).toBe("Type check failed.");
    expect(shown.action.props.children).toBe("See details");
    expect(service.current.recordLive).not.toHaveBeenCalled();

    shown.action.props.onClick();
    expect(useDeployDialog.getState().request?.deployId).toBe("d1");
  });

  it("DialogOpen_DeployEnds_NoToast_AndClosingLaterDoesNotAnnounceIt", async () => {
    answer(entry({}));
    renderWithProviders(<DeployWatcher />);
    await tick(100);
    await showDialog();
    answer(entry({ status: "succeeded", stage: "done" }));
    await tick(5_500);
    await tick(5_500);
    act(() => useDeployDialog.getState().close());
    await tick(5_500);

    expect(toasts.toast).not.toHaveBeenCalled();
  });

  it("SameDeploy_IsNeverAnnouncedTwice_AlsoAfterTheWatcherIsMountedAgain", async () => {
    answer(entry({}));
    const first = renderWithProviders(<DeployWatcher />);
    await tick(100);
    answer(entry({ status: "succeeded", stage: "done" }));
    await tick(5_500);
    await tick(5_500);
    expect(toasts.toast).toHaveBeenCalledTimes(1);

    first.unmount();
    renderWithProviders(<DeployWatcher />);
    await tick(100);
    await tick(5_500);
    expect(toasts.toast).toHaveBeenCalledTimes(1);
  });

  it("LeftThePageAndCameBackAfterTheEnd_ShowsTheResultOnce", async () => {
    answer(entry({}));
    const first = renderWithProviders(<DeployWatcher />);
    await tick(100);
    first.unmount();

    answer(entry({ status: "succeeded", stage: "done" }));
    renderWithProviders(<DeployWatcher />);
    await tick(100);
    await tick(5_500);

    expect(toasts.toast).toHaveBeenCalledTimes(1);
    expect(toasts.toast.mock.calls[0][0].variant).toBe("success");
  });

  it("OldFinishedDeploy_NeverSeenRunning_IsNotAnnounced", async () => {
    answer(entry({ status: "succeeded", stage: "done" }));
    renderWithProviders(<DeployWatcher />);
    await tick(100);
    await tick(5_500);

    expect(toasts.toast).not.toHaveBeenCalled();
  });
});
