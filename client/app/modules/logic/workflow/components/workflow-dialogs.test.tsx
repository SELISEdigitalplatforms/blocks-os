import React from "react";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { beforeEach, describe, expect, it, vi } from "vitest";

// The scoped-path helper is genesis'. Outside an `/app/:itemId` route it prefixes `/app/` and an empty id, so these
// tests (about what the page asks the router for, not about genesis) take it as the identity.
vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  useScopedPath: () => (path: string) => path,
}));

const api = vi.hoisted(() => ({
  create: vi.fn(),
  update: vi.fn(),
  del: vi.fn(),
  duplicate: vi.fn(),
}));
const toasts = vi.hoisted(() => ({
  showErrorToast: vi.fn(),
  showSuccessToast: vi.fn(),
  showInfoToast: vi.fn(),
}));
const navigate = vi.hoisted(() => vi.fn());

vi.mock("@/modules/logic/workflow/hooks/use-workflow-api", () => ({
  useCreateWorkflow: () => ({ isPending: false, mutateAsync: api.create }),
  useUpdateWorkflow: () => ({ isPending: false, mutateAsync: api.update }),
  useDeleteWorkflow: () => ({ isPending: false, mutateAsync: api.del }),
  useDuplicateWorkflow: () => ({ isPending: false, mutateAsync: api.duplicate }),
}));
vi.mock("@/hooks/use-toast", () => toasts);
vi.mock("react-router", async (orig) => {
  const actual = (await orig()) as Record<string, unknown>;
  return { ...actual, useNavigate: () => navigate };
});

import { AddWorkflow } from "@/modules/logic/workflow/components/add-workflow/add-workflow";
import { RenameWorkflow } from "@/modules/logic/workflow/components/rename-workflow/rename-workflow";
import { DeleteWorkflow } from "@/modules/logic/workflow/components/delete-workflow/delete-workflow";
import { DuplicateWorkflow } from "@/modules/logic/workflow/components/duplicate-workflow/duplicate-workflow";
import { PublishConfirmationModal } from "@/modules/logic/workflow/components/workflow-confirmation-modals";
import { PublishWorkflowModal } from "@/modules/logic/workflow/components/publish-workflow-modal/publish-workflow-modal";
import { Banner } from "@/components/ui-kits/banner/banner";

const wrap = (ui: React.ReactElement) =>
  render(<MemoryRouter>{ui}</MemoryRouter>);

beforeEach(() => vi.clearAllMocks());

describe("AddWorkflow", () => {
  it("opens the dialog, creates a workflow and navigates", async () => {
    api.create.mockResolvedValue({ isSuccess: true, itemId: "w1" });
    wrap(<AddWorkflow />);
    fireEvent.click(screen.getByText("Add Workflow"));
    fireEvent.change(screen.getByPlaceholderText("Enter workflow name"), {
      target: { value: "My Flow" },
    });
    fireEvent.click(screen.getByText("Create"));
    await waitFor(() =>
      expect(api.create).toHaveBeenCalledWith({ name: "My Flow" }),
    );
    await waitFor(() =>
      expect(navigate).toHaveBeenCalledWith("workflow/w1"),
    );
    expect(toasts.showSuccessToast).toHaveBeenCalled();
  });

  it("surfaces a server error", async () => {
    api.create.mockResolvedValue({ isSuccess: false, errors: { m: "bad" } });
    wrap(<AddWorkflow />);
    fireEvent.click(screen.getByText("Add Workflow"));
    fireEvent.change(screen.getByPlaceholderText("Enter workflow name"), {
      target: { value: "X" },
    });
    fireEvent.click(screen.getByText("Create"));
    await waitFor(() => expect(toasts.showErrorToast).toHaveBeenCalled());
  });
});

describe("RenameWorkflow", () => {
  it("renames a workflow", async () => {
    api.update.mockResolvedValue({ isSuccess: true });
    const onOpenChange = vi.fn();
    wrap(
      <RenameWorkflow
        open
        onOpenChange={onOpenChange}
        workflowId="w1"
        initialName="Old"
      />,
    );
    fireEvent.change(screen.getByDisplayValue("Old"), {
      target: { value: "New" },
    });
    fireEvent.click(screen.getByText("Rename"));
    await waitFor(() =>
      expect(api.update).toHaveBeenCalledWith({ itemId: "w1", name: "New" }),
    );
    expect(onOpenChange).toHaveBeenCalledWith(false);
  });

  it("handles a thrown error", async () => {
    api.update.mockRejectedValue(new Error("nope"));
    wrap(
      <RenameWorkflow open onOpenChange={vi.fn()} workflowId="w1" initialName="A" />,
    );
    fireEvent.click(screen.getByText("Rename"));
    await waitFor(() => expect(toasts.showErrorToast).toHaveBeenCalled());
  });
});

describe("DeleteWorkflow", () => {
  it("deletes on confirm", async () => {
    api.del.mockResolvedValue({ isSuccess: true });
    const onOpenChange = vi.fn();
    wrap(
      <DeleteWorkflow workflowId="w1" open onOpenChange={onOpenChange} />,
    );
    fireEvent.click(screen.getByText("Yes"));
    await waitFor(() => expect(api.del).toHaveBeenCalledWith({ id: "w1" }));
    expect(onOpenChange).toHaveBeenCalledWith(false);
  });

  it("shows an error toast on failure", async () => {
    api.del.mockResolvedValue({ isSuccess: false, errors: "x" });
    wrap(<DeleteWorkflow workflowId="w1" open onOpenChange={vi.fn()} />);
    fireEvent.click(screen.getByText("Yes"));
    await waitFor(() => expect(toasts.showErrorToast).toHaveBeenCalled());
  });
});

describe("DuplicateWorkflow", () => {
  it("duplicates a workflow and navigates", async () => {
    api.duplicate.mockResolvedValue({ isSuccess: true, itemId: "w2" });
    wrap(
      <DuplicateWorkflow
        open
        onOpenChange={vi.fn()}
        workflowId="w1"
        name="Flow"
      />,
    );
    fireEvent.click(screen.getByText("Confirm"));
    await waitFor(() =>
      expect(api.duplicate).toHaveBeenCalledWith(
        expect.objectContaining({ workflowId: "w1" }),
      ),
    );
    expect(navigate).toHaveBeenCalledWith("workflow/w2");
  });
});

describe("publish dialogs notice slot (#165)", () => {
  const notice = <Banner variant="warning">Manual warning</Banner>;
  const confirm = (extra: { notice?: React.ReactNode } = {}) => (
    <PublishConfirmationModal open onOpenChange={() => {}} onConfirm={() => {}} isPending={false} {...extra} />
  );
  const versionDialog = (extra: { notice?: React.ReactNode } = {}) => (
    <PublishWorkflowModal
      open
      onOpenChange={() => {}}
      publishVersionName="Version 1"
      setPublishVersionName={() => {}}
      publishDescription=""
      setPublishDescription={() => {}}
      onPublish={() => {}}
      isPublishing={false}
      {...extra}
    />
  );

  it("H9: the first-publish confirm shows the notice between the question and the buttons, outside the description", () => {
    render(confirm({ notice }));
    const dialog = screen.getByRole("dialog");
    const alert = screen.getByRole("alert");
    expect(alert.textContent).toBe("Manual warning");
    expect(alert.closest("p")).toBeNull();
    expect(dialog.textContent).toMatch(/Are you sure you want to publish this workflow\?/);
    expect(screen.getByRole("button", { name: "Publish" })).toBeTruthy();
  });

  it("H9: the version dialog shows the notice first in its body", () => {
    render(versionDialog({ notice }));
    const alert = screen.getByRole("alert");
    expect(alert.parentElement?.className).toContain("grid gap-4 py-4");
    expect(alert.parentElement?.firstElementChild).toBe(alert);
  });

  it("C10/C17: without a notice both dialogs render as before: no alert and nothing added between their parts", () => {
    render(confirm());
    expect(screen.queryByRole("alert")).toBeNull();
    // The header (title + question) is followed directly by the buttons row.
    const header = screen.getByText("Publish workflow").parentElement!;
    expect(header.nextElementSibling?.contains(screen.getByRole("button", { name: "Publish" }))).toBe(true);
    cleanup();

    render(versionDialog());
    expect(screen.queryByRole("alert")).toBeNull();
    expect(screen.getByLabelText(/Version name/).closest(".grid.gap-4.py-4")?.firstElementChild?.className).toBe("grid gap-2");
  });
});
