import type { ReactElement } from "react";
import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { ImportPreview, UnwrappedEnvelope } from "@/components/import-review";

const svc = vi.hoisted(() => ({
  startExport: vi.fn(),
  readImportFile: vi.fn(),
  previewImport: vi.fn(),
  applyImport: vi.fn(),
}));
vi.mock("@/modules/logic/workflow/services/workflow.service", () => ({ workflowService: svc }));

const toast = vi.hoisted(() => vi.fn());
vi.mock("@/hooks/use-toast", () => ({ toast }));

// xyflow needs a real layout; the canvas is checked on its own, here only its input matters.
vi.mock(
  "@/modules/logic/workflow/components/workflow-import-dialog/workflow-compare-canvas",
  () => ({
    WorkflowCompareCanvas: ({
      title,
      nodeMarks,
    }: {
      title: string;
      nodeMarks?: Record<string, string>;
    }) => (
      <div data-testid="workflow-compare-canvas" data-marks={JSON.stringify(nodeMarks ?? {})}>
        {title}
      </div>
    ),
  }),
);

import { WorkflowImportDialog } from "@/modules/logic/workflow/components/workflow-import-dialog/workflow-import-dialog";

const FUNCTION_FIELD = "nodes[f1].parameters.functionId";
const FUNCTION_LABEL = "Send mail · function";

const envelope = (overrides: Partial<UnwrappedEnvelope> = {}): UnwrappedEnvelope => ({
  format: "blocks.logic.workflow-export",
  schemaVersion: 1,
  isLegacy: false,
  exportedAt: "2026-12-10T08:00:00Z",
  source: { environment: "dev", projectName: "Shop" },
  items: [
    { name: "Order flow", nodes: [{ id: "f1", name: "Send mail", type: "function" }] },
    { name: "" },
  ],
  secretNames: ["e2e_missing"],
  maskedValues: [],
  ...overrides,
});

const preview = (): ImportPreview => ({
  rows: [
    {
      key: "0",
      name: "Order flow",
      status: "new",
      warnings: [
        { code: "SECRET_MISSING", values: { name: "e2e_missing" } },
        { code: "NODES_DROPPED", values: { count: 1 } },
        {
          code: "REFERENCE_MISSING",
          field: FUNCTION_FIELD,
          values: { kind: "function", name: "f9" },
        },
      ],
      requires: [{ kind: "secret", name: "e2e_missing", exists: false }],
      fields: [
        {
          field: "organizationId",
          fileValue: "org-a",
          targetValue: "default",
          warning: { code: "VALUE_DOES_NOT_FIT", field: "organizationId" },
        },
        {
          field: FUNCTION_FIELD,
          fileValue: "f9",
          options: [
            { value: "f1", label: "Billing" },
            { value: "f2", label: "Mail" },
          ],
          warning: {
            code: "REFERENCE_MISSING",
            field: FUNCTION_FIELD,
            values: { kind: "function", name: "f9" },
          },
        },
      ],
    },
    {
      key: "1",
      name: "Broken",
      status: "blocked",
      reasonCode: "INVALID_ITEM",
      warnings: [],
      requires: [],
      fields: [],
    },
  ],
  secrets: { missing: ["e2e_missing"], duplicates: [], unavailable: false },
});

const refused = (code: string, values?: Record<string, unknown>) => ({ errors: { code, values } });

const wrap = (ui: ReactElement) =>
  render(
    <QueryClientProvider
      client={new QueryClient({ defaultOptions: { mutations: { retry: false } } })}
    >
      {ui}
    </QueryClientProvider>,
  );

const file = () => new File(['{"x":1}'], "workflows.json", { type: "application/json" });

const setup = async () => {
  const onOpenChange = vi.fn();
  const user = userEvent.setup({ applyAccept: false });
  wrap(<WorkflowImportDialog open onOpenChange={onOpenChange} />);
  await user.upload(screen.getByLabelText("Workflow file"), file());
  return { user, onOpenChange };
};

const importButton = () => screen.getByRole("button", { name: /^Import/ });

const pickFunction = async (user: ReturnType<typeof userEvent.setup>, name = "Billing") => {
  await user.click(screen.getByRole("combobox", { name: FUNCTION_LABEL }));
  await user.click(await screen.findByRole("option", { name }));
};

const reviewed = async () => {
  const setupResult = await setup();
  await screen.findByTestId("workflow-import-review");
  return setupResult;
};

beforeEach(() => {
  vi.clearAllMocks();
  svc.readImportFile.mockResolvedValue(envelope());
  svc.previewImport.mockResolvedValue(preview());
});

describe("WorkflowImportDialog", () => {
  it("starts on Choose file with the drop zone", () => {
    wrap(<WorkflowImportDialog open onOpenChange={vi.fn()} />);
    expect(screen.getByText("Choose file").closest("li")?.getAttribute("aria-current")).toBe(
      "step",
    );
    expect(screen.getByTestId("import-drop-zone")).toBeTruthy();
    expect(importButton()).toHaveProperty("disabled", true);
  });

  it("H5: reads the file, previews it and shows source, secrets, rows, warnings and Keep + Check fields", async () => {
    await reviewed();

    expect(svc.readImportFile.mock.calls[0][0]).toBeInstanceOf(File);
    expect(svc.previewImport.mock.calls[0][0]).toEqual({
      items: envelope().items,
      maskedValues: [],
      sourceVersion: 1,
    });
    expect(screen.getByText("workflows.json")).toBeTruthy();
    expect(screen.getByText(/From Shop \(dev\)/)).toBeTruthy();
    expect(screen.getByText(/Exported 10\/12\/2026, 08:00/)).toBeTruthy();
    expect(
      within(screen.getByTestId("import-secret-checklist")).getByText("e2e_missing"),
    ).toBeTruthy();

    const list = screen.getByTestId("import-review-list");
    expect(within(list).getByRole("tab", { name: "All 2" })).toBeTruthy();
    expect(
      within(list)
        .getByRole("checkbox", { name: "Import Order flow" })
        .getAttribute("aria-checked"),
    ).toBe("true");
    const orderRow = screen.getByTestId("workflow-import-row");
    // A new workflow is drawn once, as it is in the file.
    expect(screen.getAllByTestId("workflow-compare-canvas").map((c) => c.textContent)).toEqual([
      "In the file",
    ]);
    expect(within(orderRow).getByText("Order flow")).toBeTruthy();
    expect(within(orderRow).getByText("New")).toBeTruthy();
    expect(
      within(orderRow).getByText(
        "The secret e2e_missing is not in this environment. Add a secret with this name in Blocks OS Secrets.",
      ),
    ).toBeTruthy();
    expect(within(orderRow).getByText("1 steps are not valid and will be left out.")).toBeTruthy();
    // The field's own warning is shown once, with the field, plus the must-exist hint.
    expect(within(orderRow).getAllByText(/^The function f9 does not exist here\./)).toHaveLength(1);
    expect(
      within(orderRow).getByText(/This row will fail unless you pick an existing value/),
    ).toBeTruthy();
    expect(
      within(orderRow).getByText(
        "The value of organizationId does not fit here. Choose another value.",
      ),
    ).toBeTruthy();
    expect(within(orderRow).getByText("org-a")).toBeTruthy();
    expect(within(orderRow).getByText("default")).toBeTruthy();
    expect(within(orderRow).getByRole("combobox", { name: FUNCTION_LABEL })).toBeTruthy();
    // A missing reference must be answered before Import.
    expect(screen.getByText("Order flow needs a value")).toBeTruthy();
    expect(importButton()).toHaveProperty("disabled", true);
  });

  it("C10: a blocked row shows its reason and is fixed to skip", async () => {
    const { user } = await reviewed();
    const tick = screen.getByRole("checkbox", { name: "Import Broken" });
    expect(tick).toHaveProperty("disabled", true);
    expect(tick.getAttribute("aria-checked")).toBe("false");
    await user.click(screen.getByRole("button", { name: /^Broken/ }));
    const brokenRow = screen.getByTestId("workflow-import-row");
    expect(within(brokenRow).getByText("Blocked")).toBeTruthy();
    expect(
      within(brokenRow).getByText("This workflow is not valid in the file and cannot be imported."),
    ).toBeTruthy();
    expect(screen.queryByTestId("workflow-compare-canvas")).toBeNull();
  });

  it("C9: a refused file shows the code's text and stays on Choose file", async () => {
    svc.readImportFile.mockRejectedValue(
      refused("WRONG_FORMAT", {
        expected: "blocks.logic.workflow-export",
        actual: "blocks.logic.schedule-export",
      }),
    );
    await setup();
    expect(
      await screen.findByText("This file is not a blocks.logic.workflow-export export file."),
    ).toBeTruthy();
    expect(svc.previewImport).not.toHaveBeenCalled();
    expect(screen.queryByTestId("workflow-import-review")).toBeNull();
    expect(screen.getByTestId("import-drop-zone")).toBeTruthy();
  });

  it("H11/C10: sends create with the picked Keep + Check value, and skip for the blocked row", async () => {
    svc.applyImport.mockResolvedValue({ importId: "i1", status: "Queued", itemCount: 2 });
    const { user } = await reviewed();

    await pickFunction(user);
    expect(importButton().textContent).toBe("Import 1 workflow");
    await user.click(importButton());

    await waitFor(() => expect(svc.applyImport).toHaveBeenCalledTimes(1));
    expect(svc.applyImport.mock.calls[0][0]).toEqual({
      items: envelope().items,
      maskedValues: [],
      sourceVersion: 1,
      rows: [
        { key: "0", action: "create", fields: { [FUNCTION_FIELD]: "f1" } },
        { key: "1", action: "skip", fields: undefined },
      ],
    });
  });

  it("H6: Import stays disabled until apply answers, then the dialog closes", async () => {
    let answer: (value: unknown) => void = () => {};
    svc.applyImport.mockReturnValue(new Promise((resolve) => (answer = resolve)));
    const { user, onOpenChange } = await reviewed();

    await pickFunction(user);
    await user.click(importButton());
    await waitFor(() => expect(importButton()).toHaveProperty("disabled", true));
    expect(onOpenChange).not.toHaveBeenCalled();

    answer({ importId: "i1", status: "Queued", itemCount: 2 });
    await waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false));
    expect(toast).toHaveBeenCalledWith(expect.objectContaining({ title: "Import started" }));
  });

  it("C16: a failed apply keeps the file, choices and values, shows the error, and a retry sends a new apply", async () => {
    svc.applyImport.mockRejectedValueOnce(new Error("network"));
    svc.applyImport.mockResolvedValueOnce({ importId: "i2", status: "Queued", itemCount: 2 });
    const { user, onOpenChange } = await reviewed();

    await pickFunction(user, "Mail");
    await user.click(importButton());

    expect(await screen.findByText("The file could not be imported.")).toBeTruthy();
    expect(onOpenChange).not.toHaveBeenCalled();
    expect(screen.getByText("workflows.json")).toBeTruthy();
    expect(screen.getByRole("combobox", { name: FUNCTION_LABEL }).textContent).toContain("Mail");
    expect(importButton()).toHaveProperty("disabled", false);

    await user.click(importButton());
    await waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false));
    expect(svc.applyImport).toHaveBeenCalledTimes(2);
    expect(svc.applyImport.mock.calls[1][0]).toEqual(svc.applyImport.mock.calls[0][0]);
  });

  it("disables Import when no row is set to create", async () => {
    const { user } = await reviewed();
    await user.click(screen.getByRole("checkbox", { name: "Import Order flow" }));
    expect(importButton()).toHaveProperty("disabled", true);
    expect(importButton().textContent).toBe("Import");
  });

  it("a changed workflow is compared side by side, updated by default with the preview hash, or added as a copy", async () => {
    svc.previewImport.mockResolvedValue({
      mode: "createOrUpdate",
      rows: [
        {
          key: "0",
          name: "Order flow",
          status: "changed",
          targetId: "wf-1",
          currentHash: "h-here",
          warnings: [],
          requires: [],
          fields: [],
          changes: [
            { field: "nodes[f1].parameters.url", mine: "https://stg", incoming: "https://dev" },
            { field: "nodes[n9]", mine: { id: "n9" }, incoming: null },
          ],
          current: {
            name: "Order flow",
            nodes: [
              { id: "f1", name: "Send mail" },
              { id: "n9", name: "Old step" },
            ],
          },
          incoming: { name: "Order flow", nodes: [{ id: "f1", name: "Send mail" }] },
        },
        {
          key: "1",
          name: "Same flow",
          status: "same",
          targetId: "wf-2",
          currentHash: "h2",
          warnings: [],
          requires: [],
          fields: [],
        },
      ],
      secrets: { missing: [], duplicates: [], unavailable: false },
    });
    svc.applyImport.mockResolvedValue({ importId: "i1", status: "Queued", itemCount: 2 });
    const { user } = await reviewed();

    expect(screen.getByRole("tab", { name: "With changes 1" })).toBeTruthy();
    expect(screen.getByText("Already here · 2 changes")).toBeTruthy();
    expect(screen.getByText("Already here, nothing to change")).toBeTruthy();
    const canvases = screen.getAllByTestId("workflow-compare-canvas");
    expect(canvases.map((c) => c.textContent)).toEqual(["Here now", "After import"]);
    // The removed step is marked only where it still is; the changed step only after the import.
    expect(JSON.parse(canvases[0].dataset.marks ?? "{}")).toEqual({ n9: "removed" });
    expect(JSON.parse(canvases[1].dataset.marks ?? "{}")).toEqual({ f1: "changed" });
    const changes = screen.getByTestId("workflow-import-changes");
    expect(within(changes).getByText("Send mail")).toBeTruthy();
    expect(within(changes).getByText("url")).toBeTruthy();
    expect(within(changes).getByText("https://stg")).toBeTruthy();
    expect(within(changes).getByText("https://dev")).toBeTruthy();
    expect(within(changes).getByText("Step removed")).toBeTruthy();
    expect(
      screen.getByRole("combobox", { name: "What to do with Order flow" }).textContent,
    ).toContain("Update the one here");
    expect(importButton().textContent).toBe("Import 1 workflow");

    await user.click(importButton());
    await waitFor(() => expect(svc.applyImport).toHaveBeenCalledTimes(1));
    expect(svc.applyImport.mock.calls[0][0].rows).toEqual([
      { key: "0", action: "update", currentHash: "h-here", fields: undefined },
      { key: "1", action: "skip", currentHash: undefined, fields: undefined },
    ]);
  });

  it("a matched workflow can be added as a copy instead", async () => {
    svc.previewImport.mockResolvedValue({
      rows: [
        {
          key: "0",
          name: "Order flow",
          status: "changed",
          currentHash: "h",
          warnings: [],
          requires: [],
          fields: [],
          changes: [],
        },
      ],
      secrets: { missing: [], duplicates: [], unavailable: false },
    });
    svc.applyImport.mockResolvedValue({ importId: "i1", status: "Queued", itemCount: 1 });
    const { user } = await reviewed();
    await user.click(screen.getByRole("combobox", { name: "What to do with Order flow" }));
    await user.click(await screen.findByRole("option", { name: "Add as a copy" }));
    await user.click(importButton());
    await waitFor(() => expect(svc.applyImport).toHaveBeenCalledTimes(1));
    expect(svc.applyImport.mock.calls[0][0].rows).toEqual([
      { key: "0", action: "copy", fields: undefined },
    ]);
  });

  it("C4: Cancel at Review discards everything and calls nothing", async () => {
    const { user, onOpenChange } = await reviewed();
    await user.click(screen.getByRole("button", { name: "Cancel" }));
    expect(onOpenChange).toHaveBeenCalledWith(false);
    expect(svc.applyImport).not.toHaveBeenCalled();
  });

  it("C4: closing on Choose file calls nothing", async () => {
    const onOpenChange = vi.fn();
    const user = userEvent.setup();
    wrap(<WorkflowImportDialog open onOpenChange={onOpenChange} />);
    await user.keyboard("{Escape}");
    expect(onOpenChange).toHaveBeenCalledWith(false);
    expect(svc.readImportFile).not.toHaveBeenCalled();
    expect(svc.applyImport).not.toHaveBeenCalled();
  });

  it("a failed preview shows a Retry that previews the same file again without reading it again", async () => {
    svc.previewImport.mockRejectedValueOnce(new Error("network"));
    const { user } = await setup();
    await user.click(await screen.findByRole("button", { name: "Retry" }));
    await screen.findByTestId("workflow-import-review");
    expect(svc.readImportFile).toHaveBeenCalledTimes(1);
    expect(svc.previewImport).toHaveBeenCalledTimes(2);
  });
});
