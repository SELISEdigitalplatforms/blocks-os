import React from "react";
import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter, Route, Routes } from "react-router";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const svc = vi.hoisted(() => ({
  publishWorkflow: vi.fn().mockResolvedValue({ isSuccess: true }),
  publishWorkflowNewVersion: vi.fn().mockResolvedValue({ isSuccess: true }),
  unpublishWorkflow: vi.fn().mockResolvedValue({ isSuccess: true }),
  restoreWorkflow: vi.fn().mockResolvedValue({ isSuccess: true }),
  updateWorkflowVersion: vi.fn().mockResolvedValue({ isSuccess: true }),
}));
vi.mock("@/modules/logic/workflow/services/workflow.service", () => ({
  workflowService: svc,
}));
const toasts = vi.hoisted(() => ({
  showErrorToast: vi.fn(),
  showSuccessToast: vi.fn(),
  showInfoToast: vi.fn(),
}));
vi.mock("@/hooks/use-toast", () => toasts);

import { PublishWorkflowAction } from "@/modules/logic/workflow/components/publish-workflow-action/publish-workflow-action";
import { WorkflowVersionActionDropdown } from "@/modules/logic/workflow/components/workflow-version/workflow-version-action-dropdown";
import { WorkflowStoreProvider, useWorkflowStoreApi } from "@/modules/logic/workflow/store";

// The editor's nodes, for the Manual Trigger publish warning (#165). PublishWorkflowAction reads them from the
// workflow store, so the tree is wrapped in its provider, as in the editor; without nodes nothing changes.
// eslint-disable-next-line @typescript-eslint/no-explicit-any
const SeedNodes = ({ nodes, children }: { nodes: any[]; children: React.ReactNode }) => {
  const store = useWorkflowStoreApi();
  const [seeded] = React.useState(() => {
    if (nodes.length) store.getState().setWorkflow({ itemId: "w1", name: "W", nodes, edges: [] });
    return true;
  });
  return seeded ? <>{children}</> : null;
};

// eslint-disable-next-line @typescript-eslint/no-explicit-any
const wrap = (ui: React.ReactElement, nodes: any[] = []) => {
  const qc = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
  return render(
    <QueryClientProvider client={qc}>
      <WorkflowStoreProvider>
        <SeedNodes nodes={nodes}>
          <MemoryRouter initialEntries={["/workflow/w1"]}>
            <Routes>
              <Route path="/workflow/:id" element={ui} />
            </Routes>
          </MemoryRouter>
        </SeedNodes>
      </WorkflowStoreProvider>
    </QueryClientProvider>,
  );
};

beforeEach(() => vi.clearAllMocks());
// Radix dialogs set body pointer-events:none while open; if a test ends with a
// dialog open, reset it so the next test's clicks are not blocked.
afterEach(() => {
  document.body.style.pointerEvents = "";
});

describe("PublishWorkflowAction", () => {
  it("publishes an unpublished, clean workflow from the confirmation", async () => {
    const user = userEvent.setup();
    wrap(<PublishWorkflowAction isPublished={false} isDirty={false} />);
    await user.click(screen.getByRole("button", { name: /Publish/ }));
    const dialog = await screen.findByRole("dialog");
    await user.click(within(dialog).getByRole("button", { name: "Publish" }));
    await waitFor(() => expect(svc.publishWorkflow).toHaveBeenCalled());
  });

  it("publishes a new version from the dirty-workflow dialog", async () => {
    const user = userEvent.setup();
    wrap(<PublishWorkflowAction isPublished={false} isDirty={true} />);
    await user.click(screen.getByRole("button", { name: /Publish/ }));
    const dialog = await screen.findByRole("dialog");
    await user.click(within(dialog).getByRole("button", { name: "Publish" }));
    await waitFor(() => expect(svc.publishWorkflowNewVersion).toHaveBeenCalled());
  });

  it("unpublishes a published workflow from the confirmation", async () => {
    const user = userEvent.setup();
    wrap(<PublishWorkflowAction isPublished isDirty={false} />);
    await user.click(screen.getByRole("button", { name: "Open publish actions" }));
    await user.click(await screen.findByRole("menuitem", { name: "Unpublish" }));
    const dialog = await screen.findByRole("dialog");
    await user.click(within(dialog).getByRole("button", { name: "Unpublish" }));
    await waitFor(() => expect(svc.unpublishWorkflow).toHaveBeenCalled());
  });

  it("keeps publish available from the chevron menu", async () => {
    const user = userEvent.setup();
    wrap(<PublishWorkflowAction isPublished={false} isDirty={false} />);
    await user.click(screen.getByRole("button", { name: "Open publish actions" }));
    await user.click(await screen.findByRole("menuitem", { name: "Publish" }));
    const dialog = await screen.findByRole("dialog");
    await user.click(within(dialog).getByRole("button", { name: "Publish" }));
    await waitFor(() => expect(svc.publishWorkflow).toHaveBeenCalled());
  });
});

describe("WorkflowVersionActionDropdown", () => {
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const version: any = {
    itemId: "v1",
    name: "Version 1",
    description: "desc",
    isPublished: false,
  };

  it("edits a version's details and saves", async () => {
    const user = userEvent.setup();
    wrap(
      <WorkflowVersionActionDropdown version={version}>
        <button>Menu</button>
      </WorkflowVersionActionDropdown>,
    );
    await user.click(screen.getByText("Menu"));
    await user.click(await screen.findByText("Edit version details"));
    const dialog = await screen.findByRole("dialog");
    await user.click(within(dialog).getByRole("button", { name: /Save changes/ }));
    await waitFor(() => expect(svc.updateWorkflowVersion).toHaveBeenCalled());
  });

  it("publishes an unpublished version from the confirmation", async () => {
    const user = userEvent.setup();
    wrap(
      <WorkflowVersionActionDropdown version={version}>
        <button>Menu</button>
      </WorkflowVersionActionDropdown>,
    );
    await user.click(screen.getByText("Menu"));
    await user.click(await screen.findByText("Publish version"));
    const dialog = await screen.findByRole("dialog");
    await user.click(within(dialog).getByRole("button", { name: "Publish" }));
    await waitFor(() => expect(svc.publishWorkflow).toHaveBeenCalled());
  });

  it("unpublishes a published version from the confirmation", async () => {
    const user = userEvent.setup();
    wrap(
      <WorkflowVersionActionDropdown version={{ ...version, isPublished: true }}>
        <button>Menu</button>
      </WorkflowVersionActionDropdown>,
    );
    await user.click(screen.getByText("Menu"));
    await user.click(await screen.findByText("Unpublish version"));
    const dialog = await screen.findByRole("dialog");
    await user.click(within(dialog).getByRole("button", { name: "Unpublish" }));
    await waitFor(() => expect(svc.unpublishWorkflow).toHaveBeenCalled());
  });

  it("restores a version and shows success toast", async () => {
    const user = userEvent.setup();
    wrap(
      <WorkflowVersionActionDropdown version={version}>
        <button>Menu</button>
      </WorkflowVersionActionDropdown>,
    );
    await user.click(screen.getByText("Menu"));
    await user.click(await screen.findByText("Restore version"));
    await waitFor(() => expect(svc.restoreWorkflow).toHaveBeenCalled());
    await waitFor(() =>
      expect(toasts.showSuccessToast).toHaveBeenCalledWith({
        description: "Workflow version successfully restored.",
      }),
    );
  });

  it("shows error toast when restoring a version fails", async () => {
    svc.restoreWorkflow.mockRejectedValueOnce(new Error("Restore failed"));
    const user = userEvent.setup();
    wrap(
      <WorkflowVersionActionDropdown version={version}>
        <button>Menu</button>
      </WorkflowVersionActionDropdown>,
    );
    await user.click(screen.getByText("Menu"));
    await user.click(await screen.findByText("Restore version"));
    await waitFor(() =>
      expect(toasts.showErrorToast).toHaveBeenCalledWith({
        errors: "Restore failed",
      }),
    );
  });

  it("opens the publish confirmation for an unpublished version", async () => {
    const user = userEvent.setup();
    wrap(
      <WorkflowVersionActionDropdown version={version}>
        <button>Menu</button>
      </WorkflowVersionActionDropdown>,
    );
    await user.click(screen.getByText("Menu"));
    await user.click(await screen.findByText("Publish version"));
    await waitFor(() => expect(document.querySelector("[role='dialog']")).toBeTruthy());
  });

  it("offers unpublish for a published version", async () => {
    const user = userEvent.setup();
    wrap(
      <WorkflowVersionActionDropdown version={{ ...version, isPublished: true }}>
        <button>Menu</button>
      </WorkflowVersionActionDropdown>,
    );
    await user.click(screen.getByText("Menu"));
    expect(await screen.findByText("Unpublish version")).toBeTruthy();
  });
});

describe("PublishWorkflowAction Manual Trigger warning (#165)", () => {
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const trigger = (id: string, type: string): any => ({
    id,
    name: id,
    type,
    category: "trigger",
    version: "v2",
    position: { x: 0, y: 0 },
    data: {},
  });
  const SOME = "Manual Triggers never start the published workflow. Only its other triggers do.";
  const ALL = "This workflow has only Manual Triggers, so it cannot be published. Add another trigger to publish it.";

  it.each([
    ["first-publish confirm", false, svc.publishWorkflow],
    ["version dialog", true, svc.publishWorkflowNewVersion],
  ])(
    "H9/H11: the %s warns when Manual Triggers sit next to other triggers, then publishes as before",
    async (_l, isDirty, publish) => {
      const user = userEvent.setup();
      wrap(<PublishWorkflowAction isPublished={false} isDirty={isDirty} />, [
        trigger("m1", "manual"),
        trigger("h1", "webhook"),
      ]);
      await user.click(screen.getByRole("button", { name: /Publish/ }));
      const dialog = await screen.findByRole("dialog");
      expect(within(dialog).getByRole("alert").textContent).toBe(SOME);
      await user.click(within(dialog).getByRole("button", { name: "Publish" }));
      await waitFor(() => expect(publish).toHaveBeenCalled());
    },
  );

  it.each([
    ["first-publish confirm", false, svc.publishWorkflow],
    ["version dialog", true, svc.publishWorkflowNewVersion],
  ])(
    "the %s refuses to publish when every trigger is a Manual Trigger",
    async (_l, isDirty, publish) => {
      const user = userEvent.setup();
      wrap(<PublishWorkflowAction isPublished={false} isDirty={isDirty} />, [
        trigger("m1", "manual"),
        trigger("m2", "manual"),
      ]);
      await user.click(screen.getByRole("button", { name: /Publish/ }));
      const dialog = await screen.findByRole("dialog");
      expect(within(dialog).getByRole("alert").textContent).toBe(ALL);
      const publishButton = within(dialog).getByRole("button", { name: "Publish" });
      expect(publishButton).toBeDisabled();
      await user.click(publishButton);
      expect(publish).not.toHaveBeenCalled();
    },
  );

  it.each([
    ["first-publish confirm", false],
    ["version dialog", true],
  ])("C10: the %s shows no warning without a Manual Trigger", async (_l, isDirty) => {
    const user = userEvent.setup();
    wrap(<PublishWorkflowAction isPublished={false} isDirty={isDirty} />, [
      trigger("h1", "webhook"),
    ]);
    await user.click(screen.getByRole("button", { name: /Publish/ }));
    const dialog = await screen.findByRole("dialog");
    expect(within(dialog).queryByRole("alert")).toBeNull();
  });

  it("C17: publishing a version from version history shows no warning, even with Manual Triggers in the editor", async () => {
    const user = userEvent.setup();
    wrap(
      <WorkflowVersionActionDropdown
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        version={{ itemId: "v1", name: "Version 1", isPublished: false } as any}
      >
        <button>Menu</button>
      </WorkflowVersionActionDropdown>,
      [trigger("m1", "manual")],
    );
    await user.click(screen.getByText("Menu"));
    await user.click(await screen.findByText("Publish version"));
    const dialog = await screen.findByRole("dialog");
    expect(within(dialog).queryByRole("alert")).toBeNull();
    expect(within(dialog).queryByText(ALL)).toBeNull();
    expect(within(dialog).queryByText(SOME)).toBeNull();
  });
});
