import React from "react";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter } from "react-router";
import { TooltipProvider } from "@/components/ui-kits/tooltip/tooltip";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

// The scoped-path helper is genesis'. Outside an `/app/:itemId` route it prefixes `/app/` and an empty id, so these
// tests (about what the page asks the router for, not about genesis) take it as the identity.
vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  useScopedPath: () => (path: string) => path,
}));

const navigate = vi.hoisted(() => vi.fn());
vi.mock("react-router", async (orig) => {
  const actual = (await orig()) as Record<string, unknown>;
  return { ...actual, useNavigate: () => navigate };
});
const svc = vi.hoisted(() => ({
  deleteWorkflow: vi.fn().mockResolvedValue({ isSuccess: true }),
  duplicateWorkflow: vi.fn().mockResolvedValue({ isSuccess: true }),
  createWorkflow: vi.fn().mockResolvedValue({ isSuccess: true, itemId: "NEW" }),
  updateWorkflow: vi.fn().mockResolvedValue({ isSuccess: true }),
  publishWorkflow: vi.fn().mockResolvedValue({ isSuccess: true }),
  publishWorkflowNewVersion: vi.fn().mockResolvedValue({ isSuccess: true }),
  unpublishWorkflow: vi.fn().mockResolvedValue({ isSuccess: true }),
  getWorkflowById: vi.fn().mockResolvedValue({
    isSuccess: true,
    data: { name: "wf", description: "", settings: {}, nodes: [], edges: [] },
  }),
}));
vi.mock("@/modules/logic/workflow/services/workflow.service", () => ({
  workflowService: svc,
}));
const exportHook = vi.hoisted(() => ({
  startExport: vi.fn(),
  pendingSelection: undefined as unknown,
}));
vi.mock("@/modules/logic/workflow/hooks/use-workflow-transfer", () => ({
  useWorkflowExport: () => exportHook,
}));
vi.mock("@/modules/logic/workflow/components/workflow-import-dialog", () => ({
  WorkflowImportDialog: ({ open }: { open: boolean }) => (open ? <div role="dialog" /> : null),
}));
import {
  WorkflowList,
  WorkflowTransferActions,
} from "@/modules/logic/workflow/components/workflow-list";

const wf = (id: string, extra: Record<string, unknown> = {}) => ({
  itemId: id,
  name: `Flow ${id}`,
  createdDate: "2023-01-01T00:00:00Z",
  lastUpdatedDate: "2023-02-01T00:00:00Z",
  isPublished: false,
  isDirty: false,
  ...extra,
});

const wrap = (ui: React.ReactElement) => {
  const qc = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
  return render(
    <QueryClientProvider client={qc}>
      <MemoryRouter>
        <TooltipProvider>{ui}</TooltipProvider>
      </MemoryRouter>
    </QueryClientProvider>,
  );
};

beforeEach(() => {
  vi.clearAllMocks();
  exportHook.pendingSelection = undefined;
});
afterEach(() => {
  document.body.style.pointerEvents = "";
});

describe("WorkflowList", () => {
  it("renders a skeleton while loading", () => {
    const { container } = wrap(<WorkflowList workflow={[]} isLoading />);
    expect(container.querySelectorAll("tbody tr").length).toBeGreaterThan(0);
  });

  it("shows the empty state", () => {
    wrap(<WorkflowList workflow={[]} isLoading={false} />);
    expect(screen.getByText("Create your first workflow")).toBeTruthy();
    expect(screen.getByText("Create workflow")).toBeTruthy();
  });

  it("shows the Import control in the empty state", () => {
    wrap(<WorkflowList workflow={[]} isLoading={false} />);
    expect(screen.getByRole("button", { name: /import/i })).toBeTruthy();
  });

  it("H1: Export in the row menu starts an export of that one workflow", async () => {
    const user = userEvent.setup();
    wrap(
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      <WorkflowList workflow={[wf("42") as any]} isLoading={false} />,
    );
    const triggers = screen.getAllByRole("button");
    await user.click(triggers[triggers.length - 1]);
    await user.click(await screen.findByText("Export"));
    expect(exportHook.startExport).toHaveBeenCalledWith({ workflowIds: ["42"] });
    expect(navigate).not.toHaveBeenCalled();
  });

  it("renders workflow rows with name and status", () => {
    wrap(
      <WorkflowList
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        workflow={[wf("1"), wf("2", { isPublished: true }) as any] as any}
        isLoading={false}
      />,
    );
    expect(screen.getByText("Flow 1")).toBeTruthy();
    expect(screen.getByText("Published")).toBeTruthy();
    expect(screen.getByText("Unpublished")).toBeTruthy();
  });

  it("renders every workflow it is given (pagination is server-side)", () => {
    const workflows = Array.from({ length: 20 }, (_, i) => wf(String(i + 1)));
    wrap(
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      <WorkflowList workflow={workflows as any} isLoading={false} />,
    );
    expect(screen.getByText("Flow 1")).toBeTruthy();
    expect(screen.getByText("Flow 20")).toBeTruthy();
  });

  it("navigates when a row is clicked", () => {
    wrap(
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      <WorkflowList workflow={[wf("9") as any]} isLoading={false} />,
    );
    fireEvent.click(screen.getByText("Flow 9"));
    expect(navigate).toHaveBeenCalledWith("workflow/9");
  });

  it("opens the delete dialog from the row menu", async () => {
    const user = userEvent.setup();
    wrap(
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      <WorkflowList workflow={[wf("5") as any]} isLoading={false} />,
    );
    // open the actions dropdown (the ellipsis trigger)
    const triggers = screen.getAllByRole("button");
    await user.click(triggers[triggers.length - 1]);
    await user.click(await screen.findByText("Delete"));
    await waitFor(() => expect(screen.getByText("Delete Workflow")).toBeTruthy());
  });

  it("opens the rename dialog from the row menu", async () => {
    const user = userEvent.setup();
    wrap(
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      <WorkflowList workflow={[wf("6") as any]} isLoading={false} />,
    );
    const triggers = screen.getAllByRole("button");
    await user.click(triggers[triggers.length - 1]);
    await user.click(await screen.findByText("Rename"));
    await waitFor(() => expect(screen.getByText("Rename workflow")).toBeTruthy());
  });

  it("opens the publish confirmation when toggling an unpublished workflow", () => {
    wrap(
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      <WorkflowList workflow={[wf("7") as any]} isLoading={false} />,
    );
    const toggle = screen.getByRole("switch");
    fireEvent.click(toggle);
    // a publish confirmation dialog opens
    expect(document.querySelector("[role='dialog']")).toBeTruthy();
  });

  it("publishes an unpublished clean workflow from the confirmation", async () => {
    wrap(
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      <WorkflowList workflow={[wf("8") as any]} isLoading={false} />,
    );
    fireEvent.click(screen.getByRole("switch"));
    fireEvent.click(await screen.findByText("Publish"));
    await waitFor(() => expect(svc.publishWorkflow).toHaveBeenCalled());
  });

  it("C17 (#165): the list's Publish and Publish-new dialogs show no Manual Trigger warning", async () => {
    const first = wrap(
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      <WorkflowList workflow={[wf("10") as any]} isLoading={false} />,
    );
    fireEvent.click(screen.getByRole("switch"));
    const confirm = await screen.findByRole("dialog");
    expect(confirm.querySelector("[role='alert']")).toBeNull();
    expect(confirm.textContent).not.toMatch(/Manual Trigger/);
    first.unmount();

    wrap(
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      <WorkflowList workflow={[wf("11", { isDirty: true }) as any]} isLoading={false} />,
    );
    fireEvent.click(screen.getByRole("switch"));
    const versionDialog = await screen.findByRole("dialog");
    expect(versionDialog.querySelector("[role='alert']")).toBeNull();
    expect(versionDialog.textContent).not.toMatch(/Manual Trigger/);
  });

  it("opens the versioned publish modal for a dirty workflow", () => {
    wrap(
      <WorkflowList
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        workflow={[wf("9", { isDirty: true }) as any]}
        isLoading={false}
      />,
    );
    fireEvent.click(screen.getByRole("switch"));
    expect(document.querySelector("[role='dialog']")).toBeTruthy();
  });

  it("unpublishes a published workflow from the confirmation", async () => {
    wrap(
      <WorkflowList
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        workflow={[wf("10", { isPublished: true }) as any]}
        isLoading={false}
      />,
    );
    fireEvent.click(screen.getByRole("switch"));
    fireEvent.click(await screen.findByText("Unpublish"));
    await waitFor(() => expect(svc.unpublishWorkflow).toHaveBeenCalled());
  });

  it("opens the duplicate dialog from the row menu", async () => {
    const user = userEvent.setup();
    wrap(
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      <WorkflowList workflow={[wf("11") as any]} isLoading={false} />,
    );
    const triggers = screen.getAllByRole("button");
    await user.click(triggers[triggers.length - 1]);
    await user.click(await screen.findByText("Duplicate"));
    await waitFor(() => expect(screen.getByText("Duplicate workflow")).toBeTruthy());
  });

  it("H13: has no selection column unless the page asks for one", () => {
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    wrap(<WorkflowList workflow={[wf("1") as any]} isLoading={false} />);
    expect(screen.queryByRole("checkbox")).toBeNull();
  });

  it("H13: selects rows with labelled checkboxes, without opening the workflow", async () => {
    const user = userEvent.setup();
    const onSelectedIdsChange = vi.fn();
    wrap(
      <WorkflowList
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        workflow={[wf("1"), wf("2")] as any}
        isLoading={false}
        selectedIds={["2"]}
        onSelectedIdsChange={onSelectedIdsChange}
      />,
    );
    const rows = screen.getAllByRole("checkbox", { name: "Select row" });
    expect(rows.map((box) => box.getAttribute("aria-checked"))).toEqual(["false", "true"]);

    await user.click(rows[0]);
    expect(onSelectedIdsChange).toHaveBeenLastCalledWith(["1", "2"]);
    expect(navigate).not.toHaveBeenCalled();

    await user.click(screen.getByRole("checkbox", { name: "Select all" }));
    expect(onSelectedIdsChange).toHaveBeenLastCalledWith(["1", "2"]);
  });
});

describe("WorkflowTransferActions", () => {
  it("H13: Export selected (n) exports exactly the selected workflows", async () => {
    const user = userEvent.setup();
    wrap(<WorkflowTransferActions selectedIds={["a", "b"]} canExportAll />);
    await user.click(screen.getByRole("button", { name: "Export selected (2)" }));
    expect(exportHook.startExport).toHaveBeenCalledWith({ workflowIds: ["a", "b"] });
  });

  it("H13: Export reads Export all with nothing selected, and is disabled when the list is empty", () => {
    wrap(<WorkflowTransferActions selectedIds={[]} canExportAll={false} />);
    expect(screen.getByRole("button", { name: "Export all" })).toHaveProperty("disabled", true);
    expect(screen.queryByRole("button", { name: /Export selected/ })).toBeNull();
  });

  it("Import is an icon button that opens the import dialog", async () => {
    const user = userEvent.setup();
    wrap(<WorkflowTransferActions selectedIds={[]} canExportAll />);
    await user.click(screen.getByRole("button", { name: "Import" }));
    expect(await screen.findByRole("dialog")).toBeTruthy();
  });

  it("H1: Export all exports every workflow", async () => {
    const user = userEvent.setup();
    wrap(<WorkflowTransferActions selectedIds={[]} canExportAll />);
    await user.click(screen.getByRole("button", { name: "Export all" }));
    expect(exportHook.startExport).toHaveBeenCalledWith({ all: true });
  });

  it("disables Export while its request runs", () => {
    exportHook.pendingSelection = { all: true };
    wrap(<WorkflowTransferActions selectedIds={["a"]} canExportAll />);
    expect(screen.getByRole("button", { name: "Export selected (1)" })).toHaveProperty("disabled", true);
  });
});
