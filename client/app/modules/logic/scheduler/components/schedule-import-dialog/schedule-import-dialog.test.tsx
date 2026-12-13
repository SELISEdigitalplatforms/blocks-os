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
vi.mock("@/modules/logic/scheduler/services/schedule.service", () => ({ scheduleService: svc }));

const toast = vi.hoisted(() => vi.fn());
vi.mock("@/hooks/use-toast", () => ({ toast }));

import { ScheduleImportDialog } from "@/modules/logic/scheduler/components/schedule-import-dialog";

const envelope = (overrides: Partial<UnwrappedEnvelope> = {}): UnwrappedEnvelope => ({
  format: "blocks.logic.schedule-export",
  schemaVersion: 1,
  isLegacy: false,
  exportedAt: "2026-12-10T08:00:00Z",
  source: { environment: "dev", projectName: "Shop" },
  items: [
    {
      name: "Nightly sync",
      description: "Syncs at night",
      webhook: { method: "PUT" },
      tags: ["sync", "ops"],
    },
    { name: "Broken" },
  ],
  secretNames: ["apiToken"],
  maskedValues: [{ itemKey: "0", field: "webhook.headers.X-Api-Key", kind: "masked" }],
  ...overrides,
});

const preview = (): ImportPreview => ({
  rows: [
    {
      key: "0",
      name: "Nightly sync",
      status: "new",
      warnings: [
        { code: "SECRET_MISSING", values: { name: "apiToken" } },
        { code: "VALUE_MASKED", field: "webhook.headers.X-Api-Key" },
        { code: "SAME_NAME_EXISTS", field: "name" },
        { code: "ORGANIZATION_NOT_FOUND", field: "organizationId" },
      ],
      requires: [{ kind: "secret", name: "apiToken", exists: false }],
      fields: [
        {
          field: "organizationId",
          fileValue: "org-7",
          options: [{ value: "default" }, { value: "org-1", label: "Org one" }],
          warning: { code: "ORGANIZATION_NOT_FOUND", field: "organizationId" },
        },
        { field: "webhook.url", fileValue: "https://example.com/hook" },
        { field: "cronExpression", fileValue: "0 9 * * *" },
        { field: "timeZone", fileValue: "Asia/Dhaka" },
      ],
    },
    {
      key: "1",
      name: "Broken",
      status: "blocked",
      reasonCode: "CRON_INVALID",
      warnings: [],
      requires: [],
      fields: [],
    },
  ],
  secrets: { missing: ["apiToken"], duplicates: [], unavailable: false },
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

const file = () => new File(['{"x":1}'], "schedules.json", { type: "application/json" });

const setup = async () => {
  const onOpenChange = vi.fn();
  const user = userEvent.setup({ applyAccept: false });
  wrap(<ScheduleImportDialog open onOpenChange={onOpenChange} />);
  await user.upload(screen.getByLabelText("Schedule file"), file());
  return { user, onOpenChange };
};

const importButton = () => screen.getByRole("button", { name: /^Import/ });

const reviewed = async () => {
  const result = await setup();
  await screen.findByTestId("schedule-import-review");
  return result;
};

const detail = () => screen.getByTestId("schedule-import-row");

beforeEach(() => {
  vi.clearAllMocks();
  svc.readImportFile.mockResolvedValue(envelope());
  svc.previewImport.mockResolvedValue(preview());
});

describe("ScheduleImportDialog", () => {
  it("starts on Choose file with the drop zone and Import disabled", () => {
    wrap(<ScheduleImportDialog open onOpenChange={vi.fn()} />);
    expect(screen.getByText("Choose file").closest("li")?.getAttribute("aria-current")).toBe(
      "step",
    );
    expect(screen.getByTestId("import-drop-zone")).toBeTruthy();
    expect(importButton()).toHaveProperty("disabled", true);
  });

  it("H6/H7: reads the file once, previews it and shows the summary, notes, warnings, secrets and Create", async () => {
    await reviewed();

    expect(svc.readImportFile).toHaveBeenCalledTimes(1);
    expect(svc.previewImport.mock.calls[0][0]).toEqual({
      items: envelope().items,
      maskedValues: envelope().maskedValues,
      sourceVersion: 1,
    });
    expect(screen.getByText("schedules.json")).toBeTruthy();
    expect(screen.getByText(/From Shop \(dev\)/)).toBeTruthy();
    expect(screen.getByRole("tab", { name: "All 2" })).toBeTruthy();
    expect(
      screen.getByText("1 values were hidden or cleared when the file was exported."),
    ).toBeTruthy();
    expect(screen.getByText("Signing secrets are not imported.")).toBeTruthy();
    expect(
      screen.getByText(
        "Imported schedules are created inactive. Check each one, then activate it.",
      ),
    ).toBeTruthy();
    expect(
      within(screen.getByTestId("import-secret-checklist")).getByText("apiToken"),
    ).toBeTruthy();

    const row = detail();
    expect(within(row).getByText("Nightly sync")).toBeTruthy();
    expect(within(row).getByText("New")).toBeTruthy();
    expect(
      within(row).getByText("A schedule with this name already exists here. Both will be kept."),
    ).toBeTruthy();
    expect(
      within(row).getByText(
        "The value of webhook.headers.X-Api-Key was hidden in the file. Set it after the import.",
      ),
    ).toBeTruthy();
    expect(within(row).getByText("Needs secrets: apiToken")).toBeTruthy();
    expect(
      screen.getByRole("checkbox", { name: "Import Nightly sync" }).getAttribute("aria-checked"),
    ).toBe("true");
    expect(importButton()).toHaveProperty("disabled", false);
    expect(importButton().textContent).toBe("Import 1 schedule");
  });

  it("C1: a blocked row shows its reason, has no Check values and cannot be created", async () => {
    const { user } = await reviewed();
    const create = screen.getByRole("checkbox", { name: "Import Broken" });
    expect(create).toHaveProperty("disabled", true);
    expect(create.getAttribute("aria-checked")).toBe("false");
    await user.click(screen.getByRole("button", { name: /^Broken/ }));
    const blocked = detail();
    expect(within(blocked).getByText("Blocked")).toBeTruthy();
    expect(
      within(blocked).getByText("The cron expression is not a valid 5-field cron."),
    ).toBeTruthy();
    expect(within(blocked).queryByRole("textbox")).toBeNull();
  });

  it("C6: a refused file shows the code's text in an alert and stays on Choose file", async () => {
    svc.readImportFile.mockRejectedValue(
      refused("WRONG_FORMAT", { expected: "blocks.logic.schedule-export" }),
    );
    await setup();
    const alert = await screen.findByRole("alert");
    expect(alert.textContent).toContain(
      "This file is not a blocks.logic.schedule-export export file.",
    );
    expect(svc.previewImport).not.toHaveBeenCalled();
    expect(screen.queryByTestId("schedule-import-review")).toBeNull();
    expect(screen.getByTestId("import-drop-zone")).toBeTruthy();
  });

  it("H9: sends create with the user's changed values only, and skip for the blocked row", async () => {
    svc.applyImport.mockResolvedValue({ jobId: "i1", status: "Queued" });
    const { user } = await reviewed();
    const row = detail();

    expect(within(row).getByText("Syncs at night")).toBeTruthy();
    expect(within(row).getByText("PUT")).toBeTruthy();
    expect(within(row).getByText("sync, ops")).toBeTruthy();
    expect(within(row).getByRole("combobox", { name: "Timezone" }).textContent).toContain(
      "Asia/Dhaka",
    );
    const url = within(row).getByRole("textbox", { name: "webhook.url" });
    expect((url as HTMLInputElement).value).toBe("https://example.com/hook");
    await user.clear(url);
    await user.type(url, "https://example.com/hook2");
    await user.click(within(row).getByRole("combobox", { name: "organizationId" }));
    await user.click(await screen.findByRole("option", { name: "Org one" }));
    await user.click(importButton());

    await waitFor(() => expect(svc.applyImport).toHaveBeenCalledTimes(1));
    expect(svc.applyImport.mock.calls[0][0]).toEqual({
      items: envelope().items,
      maskedValues: envelope().maskedValues,
      sourceVersion: 1,
      rows: [
        {
          key: "0",
          action: "create",
          fields: { organizationId: "org-1", "webhook.url": "https://example.com/hook2" },
        },
        { key: "1", action: "skip", fields: undefined },
      ],
    });
  });

  it("an invalid edit shows the form validator's error and disables Import", async () => {
    const { user } = await reviewed();
    const row = detail();

    const cron = within(row).getByRole("textbox", { name: "cronExpression" });
    await user.clear(cron);
    await user.type(cron, "0 0 9 * * *");
    expect(within(row).getByText(/5 fields/)).toBeTruthy();
    expect(screen.getByText("Nightly sync has a value to fix")).toBeTruthy();
    expect(importButton()).toHaveProperty("disabled", true);

    await user.clear(cron);
    await user.type(cron, "0 9 * * *");
    expect(importButton()).toHaveProperty("disabled", false);
  });

  it("H8: Import stays disabled and the dialog open until apply answers, then it closes", async () => {
    let answer: (value: unknown) => void = () => {};
    svc.applyImport.mockReturnValue(new Promise((resolve) => (answer = resolve)));
    const { user, onOpenChange } = await reviewed();

    await user.click(importButton());
    await waitFor(() => expect(importButton()).toHaveProperty("disabled", true));
    await user.keyboard("{Escape}");
    expect(onOpenChange).not.toHaveBeenCalled();

    answer({ jobId: "i1", status: "Queued" });
    await waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false));
    expect(toast).toHaveBeenCalledWith(
      expect.objectContaining({
        title: "Import started",
      }),
    );
  });

  it("a refused apply shows an alert, keeps the review and enables Import again", async () => {
    svc.applyImport.mockRejectedValueOnce(refused("INVALID_CHOICES"));
    const { user, onOpenChange } = await reviewed();

    await user.click(importButton());

    expect(
      await screen.findByText("The import choices do not match the file. Check the preview again."),
    ).toBeTruthy();
    expect(onOpenChange).not.toHaveBeenCalled();
    expect(screen.getByTestId("schedule-import-review")).toBeTruthy();
    expect(importButton()).toHaveProperty("disabled", false);
  });

  it("disables Import when no row is set to create", async () => {
    const { user } = await reviewed();
    await user.click(screen.getByRole("checkbox", { name: "Import Nightly sync" }));
    expect(importButton()).toHaveProperty("disabled", true);
  });

  it("a changed schedule shows Field · Here now · After import and is updated with the preview hash", async () => {
    svc.previewImport.mockResolvedValue({
      mode: "createOrUpdate",
      rows: [
        {
          key: "0",
          name: "Nightly sync",
          status: "changed",
          targetId: "s-1",
          currentHash: "h-here",
          warnings: [],
          requires: [],
          fields: [],
          changes: [{ field: "cronExpression", mine: "0 9 * * *", incoming: "30 1 * * *" }],
        },
      ],
      secrets: { missing: [], duplicates: [], unavailable: false },
    });
    svc.applyImport.mockResolvedValue({ jobId: "i1", status: "Queued" });
    const { user } = await reviewed();

    const table = screen.getByTestId("schedule-import-changes");
    expect(within(table).getByText("cronExpression")).toBeTruthy();
    expect(within(table).getByText("0 9 * * *")).toBeTruthy();
    expect(within(table).getByText("30 1 * * *")).toBeTruthy();
    expect(
      screen.getByText("An updated schedule keeps whether it is active or paused."),
    ).toBeTruthy();
    expect(
      screen.getByRole("combobox", { name: "What to do with Nightly sync" }).textContent,
    ).toContain("Update the one here");

    await user.click(importButton());
    await waitFor(() => expect(svc.applyImport).toHaveBeenCalledTimes(1));
    expect(svc.applyImport.mock.calls[0][0].rows).toEqual([
      { key: "0", action: "update", currentHash: "h-here", fields: undefined },
    ]);
  });

  it("C13: Cancel at Review discards everything and makes no apply request", async () => {
    const { user, onOpenChange } = await reviewed();
    await user.click(screen.getByRole("button", { name: "Cancel" }));
    expect(onOpenChange).toHaveBeenCalledWith(false);
    expect(svc.applyImport).not.toHaveBeenCalled();
  });

  it("C13: closing on Choose file calls nothing", async () => {
    const onOpenChange = vi.fn();
    const user = userEvent.setup();
    wrap(<ScheduleImportDialog open onOpenChange={onOpenChange} />);
    await user.keyboard("{Escape}");
    expect(onOpenChange).toHaveBeenCalledWith(false);
    expect(svc.readImportFile).not.toHaveBeenCalled();
    expect(svc.applyImport).not.toHaveBeenCalled();
  });

  it("a failed preview shows a Retry that previews the same items without reading the file again", async () => {
    svc.previewImport.mockRejectedValueOnce(new Error("network"));
    const { user } = await setup();
    await user.click(await screen.findByRole("button", { name: "Retry" }));
    await screen.findByTestId("schedule-import-review");
    expect(svc.readImportFile).toHaveBeenCalledTimes(1);
    expect(svc.previewImport).toHaveBeenCalledTimes(2);
  });
});
