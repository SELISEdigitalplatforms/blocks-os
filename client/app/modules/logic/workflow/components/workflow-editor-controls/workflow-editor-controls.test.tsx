import { act, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useState } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { useWorkflowStoreApi, type WorkflowStore } from "@/modules/logic/workflow/store";
import { WorkflowEditorControls } from "@/modules/logic/workflow/components/workflow-editor-controls/workflow-editor-controls";
import { workflowService } from "@/modules/logic/workflow/services/workflow.service";

vi.mock("@/modules/logic/workflow/services/workflow.service", () => ({
  workflowService: {
    triggerListener: vi.fn().mockResolvedValue({ isSuccess: true }),
    getWorkflowExecutionById: vi.fn().mockResolvedValue({ data: {} }),
    updateWorkflow: vi.fn().mockResolvedValue({ id: "wf123", isSuccess: true }),
    manualRun: vi.fn().mockResolvedValue({ isSuccess: true, itemId: "e9" }),
  },
}));
const toast = vi.hoisted(() => ({ showErrorToast: vi.fn(), showAccessDeniedToast: vi.fn() }));
vi.mock("@/hooks/use-toast", () => toast);

// eslint-disable-next-line @typescript-eslint/no-explicit-any
const triggerNode = (id: string, name?: string): any => ({
  id,
  name: name || id,
  type: "webhook",
  category: "trigger",
  position: { x: 0, y: 0 },
  parameters: {},
  data: {},
});

beforeEach(() => vi.clearAllMocks());

describe("WorkflowEditorControls", () => {
  it("renders the control buttons and triggers view actions", async () => {
    const user = userEvent.setup();
    renderWithProviders(<WorkflowEditorControls />);
    // Fit View / Zoom in / Zoom out / Organize / Open Node Library
    const buttons = screen.getAllByRole("button");
    expect(buttons.length).toBeGreaterThanOrEqual(5);
    for (const b of buttons) {
      await user.click(b);
    }
  });

  it("hides organize/library controls in readonly mode", () => {
    renderWithProviders(<WorkflowEditorControls readonly />);
    const buttons = screen.getAllByRole("button");
    // readonly slices to the first three view controls
    expect(buttons).toHaveLength(3);
  });

  it("shows a single execute button when there is one trigger node and automatically saves workflow on click", async () => {
    const user = userEvent.setup();
    const node = triggerNode("t1");
    renderWithProviders(<WorkflowEditorControls />, {
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      seedWorkflow: (store: any) => {
        store.getState().setWorkflow({
          itemId: "wf123",
          name: "Test WF",
          nodes: [node],
          edges: [],
        });
      },
    });
    // now there is an execute-workflow button in addition to the view controls
    const buttons = screen.getAllByRole("button");
    expect(buttons.length).toBeGreaterThan(5);
    // click the execute button (last one)
    await user.click(buttons[buttons.length - 1]);

    await waitFor(() => {
      expect(workflowService.updateWorkflow).toHaveBeenCalledWith(
        expect.objectContaining({
          itemId: "wf123",
          nodes: [expect.objectContaining({ id: "t1" })],
          edges: [],
        }),
        expect.anything(),
      );
      expect(workflowService.triggerListener).toHaveBeenCalledWith(
        expect.objectContaining({
          WorkflowId: "wf123",
          TriggerId: "t1",
          EnableListener: true,
        }),
      );
    });
  });

  it("automatically saves workflow when executing a trigger from dropdown with multiple triggers", async () => {
    const user = userEvent.setup();
    const node1 = triggerNode("t1", "Trigger One");
    const node2 = triggerNode("t2", "Trigger Two");
    renderWithProviders(<WorkflowEditorControls />, {
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      seedWorkflow: (store: any) => {
        store.getState().setWorkflow({
          itemId: "wf123",
          name: "Test WF",
          nodes: [node1, node2],
          edges: [],
        });
      },
    });

    const buttons = screen.getAllByRole("button");
    const playDropdownBtn = buttons[buttons.length - 1];
    await user.click(playDropdownBtn);

    const triggerItem = await screen.findByRole("menuitem", { name: "Trigger Two" });
    await user.click(triggerItem);

    await waitFor(() => {
      expect(workflowService.updateWorkflow).toHaveBeenCalledWith(
        expect.objectContaining({
          itemId: "wf123",
          nodes: expect.arrayContaining([
            expect.objectContaining({ id: "t1" }),
            expect.objectContaining({ id: "t2" }),
          ]),
          edges: [],
        }),
        expect.anything(),
      );
      expect(workflowService.triggerListener).toHaveBeenCalledWith(
        expect.objectContaining({
          WorkflowId: "wf123",
          TriggerId: "t2",
          EnableListener: true,
        }),
      );
    });
  });
});

describe("WorkflowEditorControls Manual Trigger (#165)", () => {
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const manualNode = (id: string, name: string): any => ({
    ...triggerNode(id, name),
    type: "manual",
    version: "v2",
  });
  const svc = vi.mocked(workflowService);

  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const renderControls = (nodes: any[], extraSeed?: (store: WorkflowStore) => void) => {
    let store!: WorkflowStore;
    const utils = renderWithProviders(<WorkflowEditorControls />, {
      seedWorkflow: (s) => {
        store = s;
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        s.getState().setWorkflow({ itemId: "wf123", name: "Test WF", nodes, edges: [] } as any);
        extraSeed?.(s);
      },
    });
    return { ...utils, store };
  };
  const playButton = () => screen.getAllByRole("button").at(-1)!;
  const emitFinished = (executionId: string, workflowId = "wf123") =>
    window.dispatchEvent(
      new CustomEvent("WorkflowNotification", {
        detail: JSON.stringify({
          denormalizedPayload: JSON.stringify({
            Information: { code: "WF004", workflowId, executionId },
          }),
        }),
      }),
    );
  const expectIdle = () => {
    expect(playButton().getAttribute("aria-busy")).toBeNull();
    expect((playButton() as HTMLButtonElement).disabled).toBe(false);
  };

  afterEach(() => {
    vi.useRealTimers();
  });

  it("H4/H5/C6/C15: a single Manual Trigger saves, then runs it, never listens, and shows the busy control", async () => {
    const user = userEvent.setup();
    renderControls([manualNode("m1", "Manual Trigger")]);
    await user.click(playButton());

    const running = await screen.findByRole("button", { name: "Running workflow" });
    expect(running.getAttribute("aria-busy")).toBe("true");
    expect((running as HTMLButtonElement).disabled).toBe(true);
    expect(svc.updateWorkflow).toHaveBeenCalledTimes(1);
    expect(svc.manualRun).toHaveBeenCalledTimes(1);
    expect(svc.manualRun).toHaveBeenCalledWith(
      { WorkflowId: "wf123", NodeId: "m1" },
      expect.anything(),
    );
    expect(svc.updateWorkflow.mock.invocationCallOrder[0]).toBeLessThan(
      svc.manualRun.mock.invocationCallOrder[0],
    );
    expect(svc.triggerListener).not.toHaveBeenCalled();

    await user.click(running);
    expect(svc.manualRun).toHaveBeenCalledTimes(1);
    expect(svc.updateWorkflow).toHaveBeenCalledTimes(1);
  });

  it("H6: the run's finished notification loads it, sets the source run and enables Play again", async () => {
    const user = userEvent.setup();
    const { store } = renderControls([manualNode("m1", "Manual Trigger")]);
    await user.click(playButton());
    await screen.findByRole("button", { name: "Running workflow" });

    await act(async () => emitFinished("e9"));
    await waitFor(() => expectIdle());
    expect(svc.getWorkflowExecutionById).toHaveBeenCalledTimes(1);
    expect(svc.getWorkflowExecutionById).toHaveBeenCalledWith({ executionId: "e9" });
    expect(store.getState().nextExecutionId).toBe("e9");
    expect(store.getState().manualRun).toBeNull();
  });

  it("H14: a finished notification that beats the start response finishes the run at once", async () => {
    let resolveRun!: (value: { isSuccess: boolean; itemId: string }) => void;
    svc.manualRun.mockImplementationOnce(() => new Promise((resolve) => (resolveRun = resolve)));
    const user = userEvent.setup();
    const { store } = renderControls([manualNode("m1", "Manual Trigger")]);
    await user.click(playButton());
    await waitFor(() => expect(svc.manualRun).toHaveBeenCalled());
    expect(store.getState().manualRun?.status).toBe("starting");

    await act(async () => emitFinished("e9"));
    expect(svc.getWorkflowExecutionById).not.toHaveBeenCalled();
    await act(async () => resolveRun({ isSuccess: true, itemId: "e9" }));

    await waitFor(() =>
      expect(svc.getWorkflowExecutionById).toHaveBeenCalledWith({ executionId: "e9" }),
    );
    expect(store.getState().manualRun).toBeNull();
    expect(store.getState().earlyFinished).toEqual([]);
    expect(store.getState().nextExecutionId).toBe("e9");
    expectIdle();
  });

  it("H7/C8: from the trigger menu a Manual Trigger runs and a Webhook listens as before", async () => {
    const user = userEvent.setup();
    const first = renderControls([manualNode("m1", "Start"), triggerNode("h1", "Hook")]);
    await user.click(playButton());
    await user.click(await screen.findByRole("menuitem", { name: "Start" }));
    await waitFor(() =>
      expect(svc.manualRun).toHaveBeenCalledWith(
        { WorkflowId: "wf123", NodeId: "m1" },
        expect.anything(),
      ),
    );
    expect(await screen.findByRole("button", { name: "Running workflow" })).toBeTruthy();
    expect(svc.triggerListener).not.toHaveBeenCalled();
    first.unmount();

    vi.clearAllMocks();
    renderControls([manualNode("m1", "Start"), triggerNode("h1", "Hook")]);
    await user.click(playButton());
    await user.click(await screen.findByRole("menuitem", { name: "Hook" }));
    await waitFor(() =>
      expect(svc.triggerListener).toHaveBeenCalledWith({
        WorkflowId: "wf123",
        TriggerId: "h1",
        EnableListener: true,
      }),
    );
    expect(svc.manualRun).not.toHaveBeenCalled();
  });

  it("C4: a refusal shows the server message, returns to idle and never listens", async () => {
    svc.manualRun.mockResolvedValueOnce({
      isSuccess: false,
      errors: { Message: "The node is not a Manual Trigger" },
    });
    const user = userEvent.setup();
    const { store } = renderControls([manualNode("m1", "Manual Trigger")]);
    await user.click(playButton());
    await waitFor(() =>
      expect(toast.showErrorToast).toHaveBeenCalledWith({
        title: "Error",
        errors: "The node is not a Manual Trigger",
      }),
    );
    expect(store.getState().manualRun).toBeNull();
    expect(svc.triggerListener).not.toHaveBeenCalled();
    await waitFor(() => expectIdle());
  });

  it.each([
    [
      "a rejected request with an error message",
      () => svc.manualRun.mockRejectedValueOnce(new Error("Request failed with status code 403")),
      "Request failed with status code 403",
    ],
    [
      "a rejected request without a message",
      () => svc.manualRun.mockRejectedValueOnce("network"),
      "Failed to start workflow",
    ],
    [
      "a success without an itemId",
      () => svc.manualRun.mockResolvedValueOnce({ isSuccess: true, itemId: null }),
      "Failed to start workflow",
    ],
  ])("C4: %s shows the error or the fallback and returns to idle", async (_l, arrange, text) => {
    arrange();
    const user = userEvent.setup();
    const { store } = renderControls([manualNode("m1", "Manual Trigger")]);
    await user.click(playButton());
    await waitFor(() =>
      expect(toast.showErrorToast).toHaveBeenCalledWith({ title: "Error", errors: text }),
    );
    expect(store.getState().manualRun).toBeNull();
    expect(svc.triggerListener).not.toHaveBeenCalled();
    await waitFor(() => expectIdle());
  });

  it("C7: a start answer that arrives after the run was reset applies nothing", async () => {
    let resolveRun!: (value: { isSuccess: boolean; itemId: string }) => void;
    svc.manualRun.mockImplementationOnce(() => new Promise((resolve) => (resolveRun = resolve)));
    const user = userEvent.setup();
    const { store } = renderControls([manualNode("m1", "Manual Trigger")]);
    await user.click(playButton());
    await waitFor(() => expect(svc.manualRun).toHaveBeenCalled());

    act(() => store.getState().resetWorkflow());
    await act(async () => resolveRun({ isSuccess: true, itemId: "e9" }));
    expect(store.getState().manualRun).toBeNull();
    expect(svc.getWorkflowExecutionById).not.toHaveBeenCalled();
    expect(toast.showErrorToast).not.toHaveBeenCalled();
  });

  it("C12: the save before a manual run keeps the trigger's mock data", async () => {
    const user = userEvent.setup();
    renderControls([{ ...manualNode("m1", "Manual Trigger"), pinData: [{ id: 1 }] }]);
    await user.click(playButton());
    await waitFor(() => expect(svc.manualRun).toHaveBeenCalled());
    expect(svc.updateWorkflow).toHaveBeenCalledWith(
      expect.objectContaining({
        nodes: [expect.objectContaining({ id: "m1", pinData: [{ id: 1 }] })],
      }),
      expect.anything(),
    );
  });

  it("C15: Play and the trigger menu work from the keyboard", async () => {
    const user = userEvent.setup();
    const first = renderControls([manualNode("m1", "Manual Trigger")]);
    playButton().focus();
    await user.keyboard("{Enter}");
    await waitFor(() =>
      expect(svc.manualRun).toHaveBeenCalledWith(
        { WorkflowId: "wf123", NodeId: "m1" },
        expect.anything(),
      ),
    );
    first.unmount();

    vi.clearAllMocks();
    renderControls([triggerNode("h1", "Hook"), manualNode("m1", "Start")]);
    playButton().focus();
    await user.keyboard("{Enter}");
    expect(await screen.findByRole("menuitem", { name: "Hook" })).toBeTruthy();
    await user.keyboard("{Escape}");
    await waitFor(() => expect(screen.queryByRole("menuitem")).toBeNull());

    playButton().focus();
    await user.keyboard(" ");
    await screen.findByRole("menuitem", { name: "Hook" });
    // Opening from the keyboard focuses the first item; ArrowDown moves to the next.
    await waitFor(() => expect(document.activeElement?.textContent).toBe("Hook"));
    await user.keyboard("{ArrowDown}");
    await waitFor(() => expect(document.activeElement?.textContent).toBe("Start"));
    await user.keyboard("{Enter}");
    await waitFor(() =>
      expect(svc.manualRun).toHaveBeenCalledWith(
        { WorkflowId: "wf123", NodeId: "m1" },
        expect.anything(),
      ),
    );
    expect(svc.triggerListener).not.toHaveBeenCalled();
  });

  it("C5: a failed save shows the save error and sends no ManualRun", async () => {
    svc.updateWorkflow.mockRejectedValueOnce(new Error("Save failed"));
    const user = userEvent.setup();
    const { store } = renderControls([manualNode("m1", "Manual Trigger")]);
    await user.click(playButton());
    await waitFor(() =>
      expect(toast.showErrorToast).toHaveBeenCalledWith({ title: "Error", errors: "Save failed" }),
    );
    expect(svc.manualRun).not.toHaveBeenCalled();
    expect(store.getState().manualRun).toBeNull();
    await waitFor(() => expectIdle());
  });

  it("C3: after 120 000 ms without its notification the run is dropped with no request, and a late notification is ignored", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: false });
    const { store } = renderControls([manualNode("m1", "Manual Trigger")], (s) =>
      s.getState().setManualRun({ status: "running", nodeId: "m1", executionId: "e9" }),
    );
    expect(screen.getByRole("button", { name: "Running workflow" })).toBeTruthy();

    act(() => vi.advanceTimersByTime(119_999));
    expect(store.getState().manualRun?.status).toBe("running");
    act(() => vi.advanceTimersByTime(1));
    expect(store.getState().manualRun).toBeNull();
    expect(screen.queryByRole("button", { name: "Running workflow" })).toBeNull();
    expect(svc.getWorkflowExecutionById).not.toHaveBeenCalled();
    expect(svc.triggerListener).not.toHaveBeenCalled();
    expect(svc.manualRun).not.toHaveBeenCalled();
    expect(svc.updateWorkflow).not.toHaveBeenCalled();

    await act(async () => emitFinished("e9"));
    expect(svc.getWorkflowExecutionById).not.toHaveBeenCalled();
    expect(store.getState().nextExecutionId).toBeNull();
  });

  it("C7: opening another workflow or leaving the editor drops the run and its timer", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: false });
    const Harness = () => {
      const [show, setShow] = useState(true);
      const storeApi = useWorkflowStoreApi();
      return (
        <>
          <button type="button" onClick={() => setShow(false)}>
            hide
          </button>
          <button
            type="button"
            onClick={() =>
              storeApi
                .getState()
                .setManualRun({ status: "running", nodeId: "m1", executionId: "e9" })
            }
          >
            run
          </button>
          {show && <WorkflowEditorControls />}
        </>
      );
    };
    let store!: WorkflowStore;
    renderWithProviders(<Harness />, {
      seedWorkflow: (s) => {
        store = s;
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        s.getState().setWorkflow({
          itemId: "wf123",
          name: "A",
          nodes: [manualNode("m1", "Manual Trigger")],
          edges: [],
        } as any);
        s.getState().setManualRun({ status: "running", nodeId: "m1", executionId: "e9" });
      },
    });

    // Another workflow opens in the same editor.
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    act(() =>
      store.getState().setWorkflow({
        itemId: "wf999",
        name: "B",
        nodes: [manualNode("m2", "Manual Trigger")],
        edges: [],
      } as any),
    );
    expect(store.getState().manualRun).toBeNull();

    act(() => screen.getByRole("button", { name: "run" }).click());
    expect(store.getState().manualRun?.status).toBe("running");
    act(() => screen.getByRole("button", { name: "hide" }).click());
    expect(store.getState().manualRun).toBeNull();
    expect(vi.getTimerCount()).toBe(0);
  });
});
