import { act, renderHook, waitFor } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";

const svc = vi.hoisted(() => ({
  getWorkflowExecutionById: vi.fn().mockResolvedValue({ data: { x: 1 } }),
  triggerListener: vi.fn().mockResolvedValue({}),
}));
vi.mock("@/modules/logic/workflow/services/workflow.service", () => ({ workflowService: svc }));
const toast = vi.hoisted(() => ({ showErrorToast: vi.fn() }));
vi.mock("@/hooks/use-toast", () => toast);

import { makeHookWrapper } from "@/modules/logic/test-utils/test-providers/render";
import { useWorkflowNotification } from "@/modules/logic/workflow/hooks/use-workflow-notification";
import { useWorkflowStoreApi } from "@/modules/logic/workflow/store";
import { EXECUTION_STATUS_COMPLETED, EXECUTION_STATUS_FAILED } from "@/modules/logic/workflow/constants";

// eslint-disable-next-line @typescript-eslint/no-explicit-any
const seed = (nodeId: string) => (store: any) => {
  store.getState().setWorkflow({ itemId: "w1", name: "N" });
  store.getState().setIsListening(true, nodeId);
};

const emit = (detail: unknown) => {
  window.dispatchEvent(
    new CustomEvent("WorkflowNotification", { detail }),
  );
};

beforeEach(() => vi.clearAllMocks());

describe("useWorkflowNotification", () => {
  it("fetches execution data on a completed notification", async () => {
    renderHook(() => useWorkflowNotification(), {
      wrapper: makeHookWrapper(seed("trigger-1")),
    });
    const payload = JSON.stringify({
      Information: {
        code: "WF004",
        status: "done",
        // #165 (H13): only this workflow's notifications are acted on, so the payload names it.
        workflowId: "w1",
        executionId: "exec-1",
      },
    });
    await act(async () => {
      emit(JSON.stringify({ denormalizedPayload: payload }));
    });
    await waitFor(() =>
      expect(svc.getWorkflowExecutionById).toHaveBeenCalledWith({
        executionId: "exec-1",
      }),
    );
    expect(svc.triggerListener).toHaveBeenCalled();
  });

  it("ignores notifications when not listening", async () => {
    renderHook(() => useWorkflowNotification(), {
      wrapper: makeHookWrapper((store) =>
        store.getState().setWorkflow({ itemId: "w1", name: "N" }),
      ),
    });
    await act(async () => {
      emit(JSON.stringify({ denormalizedPayload: "{}" }));
    });
    expect(svc.getWorkflowExecutionById).not.toHaveBeenCalled();
  });

  it("swallows malformed payloads without throwing", async () => {
    renderHook(() => useWorkflowNotification(), {
      wrapper: makeHookWrapper(seed("trigger-1")),
    });
    await act(async () => {
      emit("not-json");
    });
    expect(svc.getWorkflowExecutionById).not.toHaveBeenCalled();
  });
});

describe("useWorkflowNotification filters by workflow and run (#165, #145)", () => {
  const frame = (information: Record<string, unknown>) =>
    JSON.stringify({ denormalizedPayload: JSON.stringify({ Information: information }) });
  const completed = (extra: Record<string, unknown>) => frame({ code: EXECUTION_STATUS_COMPLETED, ...extra });

  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const setup = (seedState: (store: any) => void) => {
    const { result } = renderHook(
      () => {
        useWorkflowNotification();
        return useWorkflowStoreApi();
      },
      {
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        wrapper: makeHookWrapper((store: any) => {
          store.getState().setWorkflow({ itemId: "w1", name: "N" });
          seedState(store);
        }),
      },
    );
    return () => result.current.getState();
  };
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const listening = (store: any) => {
    store.getState().setIsListening(true, "hook-1");
    store.getState().setNextExecutionId("prev");
  };

  it.each([
    ["another workflow", { workflowId: "w2", executionId: "x1" }],
    ["no workflow id", { executionId: "x1" }],
  ])("C1/H12: ignores %s while listening: no request, still listening, source run unchanged", async (_l, info) => {
    const state = setup(listening);
    await act(async () => emit(completed(info)));
    expect(svc.getWorkflowExecutionById).not.toHaveBeenCalled();
    expect(svc.triggerListener).not.toHaveBeenCalled();
    expect(state().isListening).toBe(true);
    expect(state().nextExecutionId).toBe("prev");
  });

  it("H13: this workflow's run stops the listener and loads the run as before", async () => {
    const state = setup(listening);
    await act(async () => emit(completed({ workflowId: "w1", executionId: "e1" })));
    await waitFor(() => expect(svc.getWorkflowExecutionById).toHaveBeenCalledWith({ executionId: "e1" }));
    expect(svc.triggerListener).toHaveBeenCalledWith({ WorkflowId: "w1", TriggerId: "hook-1", EnableListener: false });
    expect(state().isListening).toBe(false);
    expect(state().nextExecutionId).toBe("e1");
  });

  it("C2: a running manual run ignores another run of the same workflow", async () => {
    const state = setup((store) =>
      store.getState().setManualRun({ status: "running", nodeId: "m1", executionId: "e9" }),
    );
    await act(async () => emit(frame({ code: EXECUTION_STATUS_FAILED, workflowId: "w1", executionId: "e7" })));
    expect(svc.getWorkflowExecutionById).not.toHaveBeenCalled();
    expect(state().manualRun).toEqual({ status: "running", nodeId: "m1", executionId: "e9" });
    expect(state().nextExecutionId).toBeNull();
  });

  it.each([
    ["completed", EXECUTION_STATUS_COMPLETED],
    ["failed", EXECUTION_STATUS_FAILED],
  ])("H6: the run's own %s notification finishes it: one GetExecution, source run set", async (_l, code) => {
    const state = setup((store) =>
      store.getState().setManualRun({ status: "running", nodeId: "m1", executionId: "e9" }),
    );
    await act(async () => emit(frame({ code, workflowId: "w1", executionId: "e9" })));
    await waitFor(() => expect(svc.getWorkflowExecutionById).toHaveBeenCalledTimes(1));
    expect(svc.getWorkflowExecutionById).toHaveBeenCalledWith({ executionId: "e9" });
    expect(svc.triggerListener).not.toHaveBeenCalled();
    expect(state().manualRun).toBeNull();
    expect(state().nextExecutionId).toBe("e9");
  });

  it("H14: while starting, this workflow's finished runs are buffered and nothing else happens", async () => {
    const state = setup((store) =>
      store.getState().setManualRun({ status: "starting", nodeId: "m1", executionId: null }),
    );
    await act(async () => emit(completed({ workflowId: "w1", executionId: "e9" })));
    await act(async () => emit(completed({ workflowId: "w2", executionId: "x1" })));
    expect(state().earlyFinished).toEqual(["e9"]);
    expect(state().manualRun?.status).toBe("starting");
    expect(svc.getWorkflowExecutionById).not.toHaveBeenCalled();
    expect(state().nextExecutionId).toBeNull();
  });

  it("§5 item 3: with no tracked run and no listener, a finished notification is ignored with no request", async () => {
    const state = setup(() => {});
    await act(async () => emit(completed({ workflowId: "w1", executionId: "e9" })));
    expect(svc.getWorkflowExecutionById).not.toHaveBeenCalled();
    expect(state().nextExecutionId).toBeNull();
  });

  it("C9: non-finished codes are ignored and a malformed payload shows the existing toast without throwing", async () => {
    const state = setup((store) =>
      store.getState().setManualRun({ status: "running", nodeId: "m1", executionId: "e9" }),
    );
    await act(async () => emit(frame({ code: "WF001", workflowId: "w1", executionId: "e9" })));
    expect(state().manualRun?.status).toBe("running");
    expect(toast.showErrorToast).not.toHaveBeenCalled();
    await act(async () => emit("not-json"));
    expect(toast.showErrorToast).toHaveBeenCalledTimes(1);
    expect(svc.getWorkflowExecutionById).not.toHaveBeenCalled();
    expect(state().manualRun?.status).toBe("running");
  });
});
