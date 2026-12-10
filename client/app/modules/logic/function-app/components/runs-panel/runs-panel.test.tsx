import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";
import type { IFunctionRun } from "@/modules/logic/function-app/types/function-app.types";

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

import { RunsPanel } from "@/modules/logic/function-app/components/runs-panel/runs-panel";
import { useRunsUi } from "@/modules/logic/function-app/components/runs-panel/runs-store";

const run = (patch: Partial<IFunctionRun>): IFunctionRun => ({
  kind: "run",
  requestId: "r1",
  functionId: "create-order",
  trigger: "http",
  status: "ok",
  durationMs: 100,
  coldStart: false,
  at: "2026-12-02T10:00:00Z",
  podName: "pod-a",
  ...patch,
});

const FAILED = run({ requestId: "bad", status: "error", errorCode: "FN_FAILED", at: "2026-12-02T11:00:00Z" });
const FAILED_DETAIL = {
  requestId: "bad",
  rows: [
    {
      ...FAILED,
      errors: [{ code: "FN_FAILED", message: "Order total is not a number" }],
      logs: [{ at: "2026-12-02T10:59:59Z", level: "info" as const, message: "checking the order" }],
      logsDropped: 3,
    },
  ],
};

const renderPanel = () =>
  renderWithProviders(
    <MemoryRouter>
      <RunsPanel />
    </MemoryRouter>,
  );

describe("RunsPanel (run history)", () => {
  beforeEach(() => {
    service.current = createServiceMock();
    service.current.getWorkspace.mockResolvedValue(workspaceFixture());
    useRunsUi.setState({ selectedRequestId: null });
  });

  it("ListsTheRunsOfTheHistory_AndShowsTheStoredErrorAndLinesOfTheOpenedFailedRun", async () => {
    service.current.getRuns.mockResolvedValue({ runs: [FAILED, run({ requestId: "good", at: "2026-12-02T10:00:00Z" })] });
    service.current.getRun.mockResolvedValue(FAILED_DETAIL);

    renderPanel();

    await waitFor(() => expect(service.current.getRun).toHaveBeenCalledWith("bad"));
    expect((await screen.findAllByText("Order total is not a number")).length).toBeGreaterThan(0);
    expect(screen.getByText("checking the order")).toBeTruthy();
    expect(screen.getByText("3 earlier lines did not fit and were not stored.")).toBeTruthy();
    expect(service.current.getRuns).toHaveBeenCalledWith({ status: undefined, limit: 50, before: undefined });
  });

  it("ASuccessfulRun_SaysLogLinesAreStoredOnlyForFailedRuns", async () => {
    service.current.getRuns.mockResolvedValue({ runs: [run({ requestId: "good" })] });
    service.current.getRun.mockResolvedValue({ requestId: "good", rows: [run({ requestId: "good" })] });

    renderPanel();

    expect(await screen.findByText(/stored only for runs that had an error/i)).toBeTruthy();
  });

  it("FailedFilter_AsksTheServerForErrorRunsOnly", async () => {
    service.current.getRuns.mockResolvedValue({ runs: [] });

    renderPanel();
    fireEvent.click(await screen.findByRole("button", { name: "Failed" }));

    await waitFor(() => expect(service.current.getRuns).toHaveBeenCalledWith({ status: "error", limit: 50, before: undefined }));
  });

  it("FullPage_OffersOlderRuns_ThatAreAskedByTheTimeOfTheLastRunShown", async () => {
    const page = Array.from({ length: 50 }, (_, index) => run({ requestId: `r${index}`, at: new Date(Date.UTC(2026, 11, 2, 10, 0, 59 - index)).toISOString() }));
    service.current.getRuns.mockResolvedValueOnce({ runs: page }).mockResolvedValue({ runs: [] });
    service.current.getRun.mockResolvedValue({ requestId: "r0", rows: [page[0]] });

    renderPanel();
    fireEvent.click(await screen.findByRole("button", { name: "Load older runs" }));

    await waitFor(() => expect(service.current.getRuns).toHaveBeenLastCalledWith({ status: undefined, limit: 50, before: page[49].at }));
  });

  it("ARunOlderThanTheRetention_SaysItIsNoLongerStored", async () => {
    service.current.getRuns.mockResolvedValue({ runs: [run({ requestId: "old" })] });
    service.current.getRun.mockRejectedValue({ status: 404, errors: { code: "FN_NOT_FOUND", message: "No such run" } });

    renderPanel();

    expect(await screen.findByText(/no longer stored/i)).toBeTruthy();
  });

  it("ListError_ShowsALoadErrorInsteadOfAnEmptyList", async () => {
    service.current.getRuns.mockRejectedValue({ status: 503 });

    renderPanel();

    expect(await screen.findByText(/could not be loaded/i)).toBeTruthy();
  });

  it("NoRuns_ShowsTheEmptyHint", async () => {
    service.current.getRuns.mockResolvedValue({ runs: [] });

    renderPanel();

    expect(await screen.findByText(/No runs yet/)).toBeTruthy();
  });
});
