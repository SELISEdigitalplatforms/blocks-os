import type { ReactElement } from "react";
import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { ImportPreview, UnwrappedEnvelope } from "@/components/import-review";

const svc = vi.hoisted(() => ({
  startExport: vi.fn(),
  imports: { upload: vi.fn(), preview: vi.fn(), apply: vi.fn() },
}));
const imp = svc.imports;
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

/** The preview of the stored file: its envelope, the rows and the fingerprint to apply with. */
const answer = (p: ImportPreview = preview(), e: UnwrappedEnvelope = envelope()) => ({
  ...e,
  ...p,
  fileId: "f1",
  contentHash: "h1",
  rowChoice: "updateCopySkip",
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
  imp.upload.mockResolvedValue({ fileId: "f1", fileVersionId: "v1" });
  imp.preview.mockResolvedValue(answer());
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

    expect(imp.upload).toHaveBeenCalledTimes(1);
    expect(imp.preview.mock.calls[0][0]).toEqual({ fileId: "f1", fileVersionId: "v1" });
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
    expect(within(row).getByRole("heading", { name: "Nightly sync" })).toBeTruthy();
    expect(within(row).getByText("New")).toBeTruthy();
    expect(
      within(row).getByText("org-7 from the file does not exist in this project."),
    ).toBeTruthy();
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
    imp.upload.mockRejectedValue(
      refused("WRONG_FORMAT", { expected: "blocks.logic.schedule-export" }),
    );
    await setup();
    const alert = await screen.findByRole("alert");
    expect(alert.textContent).toContain(
      "This file is not a blocks.logic.schedule-export export file.",
    );
    expect(imp.preview).not.toHaveBeenCalled();
    expect(screen.queryByTestId("schedule-import-review")).toBeNull();
    expect(screen.getByTestId("import-drop-zone")).toBeTruthy();
  });

  it("H9: sends create with the user's changed values only, and skip for the blocked row", async () => {
    imp.apply.mockResolvedValue({ jobId: "i1", status: "Queued" });
    const { user } = await reviewed();
    const row = detail();

    const diff = within(row).getByTestId("schedule-file-diff");
    expect(within(diff).getByText("Syncs at night")).toBeTruthy();
    expect(within(diff).getByText("PUT")).toBeTruthy();
    expect(within(diff).getByText("sync, ops")).toBeTruthy();
    expect(within(diff).getByText("Asia/Dhaka")).toBeTruthy();
    expect(within(diff).getByText(/^\+\d+ lines · new schedule$/)).toBeTruthy();

    await user.click(within(row).getByRole("button", { name: "Edit url" }));
    const url = within(row).getByRole("textbox", { name: "url" });
    expect((url as HTMLInputElement).value).toBe("https://example.com/hook");
    await user.clear(url);
    await user.type(url, "https://example.com/hook2");
    expect(within(diff).getByText("https://example.com/hook2")).toBeTruthy();
    expect(within(diff).getByText("edited")).toBeTruthy();

    await user.click(within(row).getByRole("button", { name: "Choose organization" }));
    await user.click(within(row).getByRole("combobox", { name: "organization" }));
    await user.click(await screen.findByRole("option", { name: "Org one" }));
    expect(
      within(row).queryByText("org-7 from the file does not exist in this project."),
    ).toBeNull();
    await user.click(importButton());

    await waitFor(() => expect(imp.apply).toHaveBeenCalledTimes(1));
    expect(imp.apply.mock.calls[0][0]).toEqual({
      fileId: "f1",
      contentHash: "h1",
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

    await user.click(within(row).getByRole("button", { name: "Edit runs" }));
    const cron = within(row).getByRole("textbox", { name: "runs" });
    await user.clear(cron);
    await user.type(cron, "0 0 9 * * *");
    expect(within(row).getByText(/must have 5 fields/)).toBeTruthy();
    expect(screen.getByText("Nightly sync has a value to fix")).toBeTruthy();
    expect(importButton()).toHaveProperty("disabled", true);

    await user.clear(cron);
    await user.type(cron, "0 9 * * *");
    expect(importButton()).toHaveProperty("disabled", false);
  });

  it("H8: Import stays disabled and the dialog open until apply answers, then it closes", async () => {
    let answer: (value: unknown) => void = () => {};
    imp.apply.mockReturnValue(new Promise((resolve) => (answer = resolve)));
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
    imp.apply.mockRejectedValueOnce(refused("INVALID_CHOICES"));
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

  it("a changed schedule shows a split diff of here now and after import and is updated with the preview hash", async () => {
    imp.preview.mockResolvedValue(
      answer({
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
            current: { name: "Nightly sync", cronExpression: "0 9 * * *", timeZone: "UTC" },
            incoming: { name: "Nightly sync", cronExpression: "30 1 * * *", timeZone: "UTC" },
          },
        ],
        secrets: { missing: [], duplicates: [], unavailable: false },
      }),
    );
    imp.apply.mockResolvedValue({ jobId: "i1", status: "Queued" });
    const { user } = await reviewed();

    const diff = screen.getByTestId("schedule-file-diff");
    expect(within(diff).getByText("1 changed · 2 unchanged")).toBeTruthy();
    const changed = within(diff)
      .getAllByTestId("schedule-diff-line")
      .filter((line) => line.dataset.kind === "changed");
    expect(changed).toHaveLength(1);
    expect(within(changed[0]).getByText("0 9 * * *")).toBeTruthy();
    expect(within(changed[0]).getByText("30 1 * * *")).toBeTruthy();
    expect(within(changed[0]).getByText("−")).toBeTruthy();
    expect(within(changed[0]).getByText("+")).toBeTruthy();
    expect(
      screen.getByText("An updated schedule keeps whether it is active or paused."),
    ).toBeTruthy();
    expect(
      screen.getByRole("combobox", { name: "What to do with Nightly sync" }).textContent,
    ).toContain("Update the one here");

    await user.click(importButton());
    await waitFor(() => expect(imp.apply).toHaveBeenCalledTimes(1));
    expect(imp.apply.mock.calls[0][0].rows).toEqual([
      { key: "0", action: "update", currentHash: "h-here", fields: undefined },
    ]);
  });

  it("Use file value drops the edit, so the file value is sent", async () => {
    imp.apply.mockResolvedValue({ jobId: "i1", status: "Queued" });
    const { user } = await reviewed();
    const row = detail();
    await user.click(within(row).getByRole("button", { name: "Edit url" }));
    const url = within(row).getByRole("textbox", { name: "url" });
    await user.clear(url);
    await user.type(url, "https://example.com/other");
    await user.click(within(row).getByRole("button", { name: "Use file value" }));
    expect(within(row).queryByTestId("schedule-diff-editor")).toBeNull();
    expect(within(row).queryByText("edited")).toBeNull();

    await user.click(importButton());
    await waitFor(() => expect(imp.apply).toHaveBeenCalledTimes(1));
    expect(imp.apply.mock.calls[0][0].rows[0].fields).toBeUndefined();
  });

  it("Unified shows the old line above the new one", async () => {
    imp.preview.mockResolvedValue(
      answer({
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
            changes: [
              { field: "webhook.url", mine: "https://a.example", incoming: "https://b.example" },
            ],
            current: { name: "Nightly sync", webhook: { url: "https://a.example" } },
            incoming: { name: "Nightly sync", webhook: { url: "https://b.example" } },
          },
        ],
        secrets: { missing: [], duplicates: [], unavailable: false },
      }),
    );
    const { user } = await reviewed();
    await user.click(screen.getByRole("button", { name: "Unified" }));
    const diff = screen.getByTestId("schedule-file-diff");
    const old = within(diff).getByText("https://a.example");
    const next = within(diff).getByText("https://b.example");
    expect(old.compareDocumentPosition(next) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it("C13: Cancel at Review discards everything and makes no apply request", async () => {
    const { user, onOpenChange } = await reviewed();
    await user.click(screen.getByRole("button", { name: "Cancel" }));
    expect(onOpenChange).toHaveBeenCalledWith(false);
    expect(imp.apply).not.toHaveBeenCalled();
  });

  it("C13: closing on Choose file calls nothing", async () => {
    const onOpenChange = vi.fn();
    const user = userEvent.setup();
    wrap(<ScheduleImportDialog open onOpenChange={onOpenChange} />);
    await user.keyboard("{Escape}");
    expect(onOpenChange).toHaveBeenCalledWith(false);
    expect(imp.upload).not.toHaveBeenCalled();
    expect(imp.apply).not.toHaveBeenCalled();
  });

  it("a failed preview shows a Retry that previews the same items without reading the file again", async () => {
    imp.preview.mockRejectedValueOnce(new Error("network"));
    const { user } = await setup();
    await user.click(await screen.findByRole("button", { name: "Retry" }));
    await screen.findByTestId("schedule-import-review");
    expect(imp.upload).toHaveBeenCalledTimes(1);
    expect(imp.preview).toHaveBeenCalledTimes(2);
  });
});
