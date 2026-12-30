import type { ReactNode } from "react";
import { act, renderHook } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { beforeEach, describe, expect, it, vi } from "vitest";

const svc = vi.hoisted(() => ({
  startExport: vi.fn(),
  imports: { upload: vi.fn(), preview: vi.fn(), apply: vi.fn() },
}));
const imp = svc.imports;
vi.mock("@/modules/logic/workflow/services/workflow.service", () => ({ workflowService: svc }));

const toast = vi.hoisted(() => vi.fn());
vi.mock("@/hooks/use-toast", () => ({ toast }));

import {
  useWorkflowExport,
  useWorkflowImport,
  workflowBlockedText,
  workflowTransferErrorText,
  workflowWarningText,
} from "@/modules/logic/workflow/hooks/use-workflow-transfer";

/** A refused request as the HTTP client throws it: the `{ code, values }` body under `errors`. */
const refused = (code: string, values?: Record<string, unknown>) => ({ errors: { code, values } });

const wrapper = ({ children }: { children: ReactNode }) => (
  <QueryClientProvider
    client={new QueryClient({ defaultOptions: { mutations: { retry: false } } })}
  >
    {children}
  </QueryClientProvider>
);

const lastToast = () => toast.mock.calls.at(-1)?.[0] as Record<string, unknown>;

beforeEach(() => vi.clearAllMocks());

describe("useWorkflowExport", () => {
  it("H1: starts the export, says Export started and refreshes the workflow export history", async () => {
    svc.startExport.mockResolvedValue({ exportId: "e1", status: "Queued", itemCount: 2 });
    const { result } = renderHook(() => useWorkflowExport(), { wrapper });

    let ok = false;
    await act(async () => {
      ok = await result.current.startExport({ workflowIds: ["a", "b"] });
    });

    expect(ok).toBe(true);
    expect(svc.startExport.mock.calls[0][0]).toEqual({ workflowIds: ["a", "b"] });
    expect(lastToast()).toMatchObject({ variant: "success", title: "Export started" });
  });

  it("shows the request's running selection, so its button can spin", async () => {
    let finish: (value: unknown) => void = () => {};
    svc.startExport.mockReturnValue(new Promise((resolve) => (finish = resolve)));
    const { result } = renderHook(() => useWorkflowExport(), { wrapper });

    let running: Promise<boolean> = Promise.resolve(false);
    act(() => {
      running = result.current.startExport({ all: true });
    });
    await vi.waitFor(() => expect(result.current.pendingSelection).toEqual({ all: true }));
    await act(async () => {
      finish({ exportId: "e1", status: "Queued", itemCount: 1 });
      await running;
    });
    await vi.waitFor(() => expect(result.current.pendingSelection).toBeUndefined());
  });

  it("H14: words a refused export by its code (workflow code here, shared code by S1)", async () => {
    const { result } = renderHook(() => useWorkflowExport(), { wrapper });

    svc.startExport.mockRejectedValueOnce(refused("WORKFLOW_NOT_FOUND", { ids: ["x"] }));
    await act(async () => {
      await result.current.startExport({ workflowIds: ["x"] });
    });
    expect(lastToast()).toMatchObject({
      variant: "destructive",
      title: "The export could not be started",
      description: "Some selected workflows were not found. Refresh the list and try again.",
    });

    svc.startExport.mockRejectedValueOnce(refused("EXPORT_NO_ITEMS"));
    await act(async () => {
      await result.current.startExport({ all: true });
    });
    expect(lastToast().description).toBe("There is nothing to export.");

    svc.startExport.mockRejectedValueOnce(new Error("offline"));
    await act(async () => {
      await result.current.startExport({ all: true });
    });
    expect(lastToast()).toMatchObject({ title: "The export could not be started" });
    expect(lastToast().description).toBeUndefined();
  });
});

describe("useWorkflowImport", () => {
  it("puts the file in storage, then previews the stored file", async () => {
    imp.upload.mockResolvedValue({ fileId: "f1", fileVersionId: "v1" });
    imp.preview.mockResolvedValue({ fileId: "f1", contentHash: "h1", rows: [], secrets: {} });
    const { result } = renderHook(() => useWorkflowImport(), { wrapper });
    const file = new File(["{}"], "a.json");

    await act(async () => {
      const stored = await result.current.read.mutateAsync(file);
      await result.current.preview.mutateAsync(stored);
    });

    expect(imp.upload.mock.calls[0][0]).toBe(file);
    expect(imp.preview.mock.calls[0][0]).toEqual({ fileId: "f1", fileVersionId: "v1" });
  });

  it("H6: a queued apply says Import started", async () => {
    imp.apply.mockResolvedValue({ jobId: "i9", status: "Queued" });
    const { result } = renderHook(() => useWorkflowImport(), { wrapper });

    await act(async () => {
      await result.current.apply.mutateAsync({
        fileId: "f1",
        contentHash: "h1",
        rows: [{ key: "0", action: "create" }],
      });
    });

    expect(lastToast()).toEqual({ variant: "success", title: "Import started" });
  });

  it("C16: a refused apply shows no toast and rejects, so the dialog keeps its state", async () => {
    imp.apply.mockRejectedValue(refused("INVALID_CHOICES", { key: "3" }));
    const { result } = renderHook(() => useWorkflowImport(), { wrapper });

    await act(async () => {
      await expect(
        result.current.apply.mutateAsync({
          fileId: "f1",
          contentHash: "h1",
          rows: [],
        }),
      ).rejects.toBeTruthy();
    });
    expect(toast).not.toHaveBeenCalled();
  });
});

describe("workflow transfer texts (H14)", () => {
  it("words workflow codes in logic.workflow and shared codes with S1's wording", () => {
    expect(workflowTransferErrorText(refused("WORKFLOW_EXPORT_SELECTION_INVALID"))).toBe(
      "Select the workflows to export.",
    );
    expect(
      workflowTransferErrorText(
        refused("WRONG_FORMAT", { expected: "blocks.logic.workflow-export" }),
      ),
    ).toBe("This file is not a blocks.logic.workflow-export export file.");
    expect(workflowTransferErrorText(new Error("offline"))).toBe("The file could not be imported.");

    expect(workflowWarningText({ code: "NODES_DROPPED", values: { count: 2 } })).toBe(
      "2 steps are not valid and will be left out.",
    );
    expect(
      workflowWarningText({ code: "ALERT_TARGET_CLEARED", field: "settings.alert.workflowId" }),
    ).toBe("The error alert workflow is not here, so the alert will be turned off.");
    expect(
      workflowWarningText({ code: "REFERENCE_MISSING", values: { kind: "function", name: "f9" } }),
    ).toBe("The function f9 does not exist here.");
    expect(workflowWarningText({ code: "SECRET_MISSING", values: { name: "e2e_missing" } })).toBe(
      "The secret e2e_missing is not in this environment. Add a secret with this name in Blocks OS Secrets.",
    );

    expect(workflowBlockedText("INVALID_ITEM")).toBe(
      "This workflow is not valid in the file and cannot be imported.",
    );
  });
});

describe("C17: no browser-built export and no Workflow/Import call", () => {
  it("no workflow source builds a file in the browser or calls Workflow/Import", () => {
    const sources = import.meta.glob(
      ["/app/modules/logic/workflow/**/*.{ts,tsx}", "!**/*.test.*"],
      {
        query: "?raw",
        import: "default",
        eager: true,
      },
    ) as Record<string, string>;
    expect(Object.keys(sources).length).toBeGreaterThan(50);
    for (const [path, source] of Object.entries(sources)) {
      expect(source, path).not.toContain("buildWorkflowExport");
      expect(source, path).not.toMatch(/\/Workflow\/Import[`"']/);
      expect(source, path).not.toContain("useEnqueueWorkflowImport");
    }
  });
});
