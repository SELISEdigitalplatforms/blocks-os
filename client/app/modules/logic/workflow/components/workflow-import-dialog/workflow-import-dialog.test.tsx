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

import { WorkflowImportDialog } from "@/modules/logic/workflow/components/workflow-import-dialog/workflow-import-dialog";

const FUNCTION_FIELD = "nodes[f1].parameters.functionId";

const envelope = (overrides: Partial<UnwrappedEnvelope> = {}): UnwrappedEnvelope => ({
  format: "blocks.logic.workflow-export",
  schemaVersion: 1,
  isLegacy: false,
  exportedAt: "2026-12-10T08:00:00Z",
  source: { environment: "dev", projectName: "Shop" },
  items: [{ name: "Order flow" }, { name: "" }],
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

const importButton = () => screen.getByRole("button", { name: "Import" });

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
    expect(screen.getByText("Review changes").closest("li")?.getAttribute("aria-current")).toBe(
      "step",
    );
    expect(screen.getByText(/From Shop \(dev\)/)).toBeTruthy();
    expect(screen.getByText(/Exported 10\/12\/2026, 08:00/)).toBeTruthy();
    expect(
      within(screen.getByTestId("import-secret-checklist")).getByText("e2e_missing"),
    ).toBeTruthy();

    const [orderRow] = screen.getAllByTestId("workflow-import-row");
    expect(within(orderRow).getByText("Order flow")).toBeTruthy();
    expect(within(orderRow).getByText("New")).toBeTruthy();
    expect(
      within(orderRow).getByText(
        "The secret e2e_missing is not in this environment. Add a secret with this name in Blocks OS Secrets.",
      ),
    ).toBeTruthy();
    expect(within(orderRow).getByText("1 steps are not valid and will be left out.")).toBeTruthy();
    // The field's own warning is shown once, with the field, plus the must-exist hint.
    expect(within(orderRow).getAllByText("The function f9 does not exist here.")).toHaveLength(1);
    expect(
      within(orderRow).getByText("This row will fail unless you pick an existing value"),
    ).toBeTruthy();
    expect(
      within(orderRow).getByText(
        "The value of organizationId does not fit here. Choose another value.",
      ),
    ).toBeTruthy();
    expect(within(orderRow).getByText("org-a")).toBeTruthy();
    expect(within(orderRow).getByText("default")).toBeTruthy();
    expect(within(orderRow).getByRole("combobox", { name: FUNCTION_FIELD })).toBeTruthy();
    expect(within(orderRow).getByRole("switch", { name: "Create Order flow" })).toHaveProperty(
      "ariaChecked",
      "true",
    );
    expect(importButton()).toHaveProperty("disabled", false);
  });

  it("C10: a blocked row shows its reason and is fixed to skip", async () => {
    await reviewed();
    const [, brokenRow] = screen.getAllByTestId("workflow-import-row");
    expect(within(brokenRow).getByText("Blocked")).toBeTruthy();
    expect(
      within(brokenRow).getByText("This workflow is not valid in the file and cannot be imported."),
    ).toBeTruthy();
    const toggle = within(brokenRow).getByRole("switch", { name: "Create Broken" });
    expect(toggle).toHaveProperty("disabled", true);
    expect(toggle.getAttribute("aria-checked")).toBe("false");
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

    await user.click(screen.getByRole("combobox", { name: FUNCTION_FIELD }));
    await user.click(await screen.findByRole("option", { name: "Billing" }));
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

    await user.click(screen.getByRole("combobox", { name: FUNCTION_FIELD }));
    await user.click(await screen.findByRole("option", { name: "Mail" }));
    await user.click(importButton());

    expect(await screen.findByText("The file could not be imported.")).toBeTruthy();
    expect(onOpenChange).not.toHaveBeenCalled();
    expect(screen.getByTestId("import-file-card")).toBeTruthy();
    expect(screen.getByRole("combobox", { name: FUNCTION_FIELD }).textContent).toContain("Mail");
    expect(importButton()).toHaveProperty("disabled", false);

    await user.click(importButton());
    await waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false));
    expect(svc.applyImport).toHaveBeenCalledTimes(2);
    expect(svc.applyImport.mock.calls[1][0]).toEqual(svc.applyImport.mock.calls[0][0]);
  });

  it("disables Import when no row is set to create", async () => {
    const { user } = await reviewed();
    await user.click(screen.getByRole("switch", { name: "Create Order flow" }));
    expect(importButton()).toHaveProperty("disabled", true);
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
