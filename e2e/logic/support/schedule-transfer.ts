import { expect, type Locator, type Page } from "@playwright/test";
import type { ConsoleApi } from "./console-api";
import { isPost, transferApiFrom, type TransferApi } from "./workflow-transfer";

/**
 * Schedule export and import through the console (blocks-os-net-react#285, story #258 S4): the import dialog
 * (Choose file → Review → Import), the S2 jobs behind it, and the Scheduler endpoints the API steps call. The
 * generic job helpers (credentials, "finished" toasts) are S3's, in workflow-transfer.ts.
 */

export const SCHEDULER_API = "/api/logic/Scheduler";

/** The parsed export file (S1 envelope, format `blocks.logic.schedule-export`). */
export type ScheduleExportFile = {
  format: string;
  schemaVersion: number;
  items: Record<string, unknown>[];
  secretNames: string[];
  maskedValues: { itemKey: string; field: string; kind: string }[];
  [key: string]: unknown;
};

export type ScheduleView = {
  itemId: string;
  name?: string | null;
  isActive: boolean;
  timeZone?: string | null;
  webhook?: { url: string } | null;
};

export const scheduleImportDialog = (page: Page): Locator =>
  page.getByRole("dialog", { name: "Import schedules" });

/** On the Schedules page: Import → the dialog on Choose file. */
export async function openScheduleImportDialog(page: Page): Promise<Locator> {
  await page.getByRole("button", { name: "Import", exact: true }).first().click();
  const dialog = scheduleImportDialog(page);
  await expect(dialog).toBeVisible({ timeout: 15_000 });
  await expect(dialog.getByTestId("import-drop-zone")).toBeVisible();
  return dialog;
}

/** Sets the dialog's file input (hidden behind the drop zone). */
export async function chooseScheduleImportFile(
  dialog: Locator,
  name: string,
  text: string,
): Promise<void> {
  await dialog.getByLabel("Schedule file").setInputFiles({
    name,
    mimeType: "application/json",
    buffer: Buffer.from(text, "utf8"),
  });
}

/** The Review step: the server read and previewed the file. */
export async function expectScheduleReview(dialog: Locator): Promise<void> {
  await expect(dialog.getByTestId("schedule-import-review")).toBeVisible({ timeout: 60_000 });
}

/** Clicks Import, waits for the queued answer, and expects the dialog to close. */
export async function applyScheduleImport(
  page: Page,
  dialog: Locator,
): Promise<{ importId: string; api: TransferApi }> {
  const answer = page.waitForResponse(isPost(/\/Scheduler\/ApplyScheduleImport$/), {
    timeout: 60_000,
  });
  // Drift d9d7524d (PR #359): the confirm button reads "Import N schedule(s)" once the review has items to write.
  await dialog.getByRole("button", { name: /^Import( \d+ schedules?)?$/ }).click();
  const response = await answer;
  expect(response.status(), "Scheduler/ApplyScheduleImport").toBe(200);
  const body = (await response.json()) as { jobId: string; status: string };
  expect(body.status).toBe("Queued");
  await expect(dialog).toBeHidden({ timeout: 15_000 });
  return { importId: body.jobId, api: await transferApiFrom(page, response.request()) };
}

/**
 * A `blocks.logic.schedule-export` v1 file of one schedule, as the export writes it: the header value masked, the
 * `$VAR` secret named. Export files cannot be downloaded, so the import steps use this file.
 */
export function scheduleExportFile(item: {
  name: string;
  cronExpression: string;
  timeZone: string;
  payload: string;
  webhookUrl: string;
  maskedHeader: string;
  secretNames: string[];
}): ScheduleExportFile {
  return {
    format: "blocks.logic.schedule-export",
    schemaVersion: 1,
    exportedAt: new Date().toISOString(),
    items: [
      {
        name: item.name,
        cronExpression: item.cronExpression,
        timeZone: item.timeZone,
        payload: item.payload,
        webhook: { url: item.webhookUrl, method: "POST", headers: { [item.maskedHeader]: "***" } },
      },
    ],
    secretNames: item.secretNames,
    maskedValues: [{ itemKey: "0", field: `webhook.headers.${item.maskedHeader}`, kind: "masked" }],
  };
}

/** `GetSchedules` with a search key (first 100). */
export async function searchSchedules(
  api: ConsoleApi,
  searchKey: string,
): Promise<{ data: ScheduleView[]; totalCount: number }> {
  const response = await api.post(`${SCHEDULER_API}/GetSchedules`, {
    searchKey,
    pageNumber: 0,
    pageSize: 100,
  });
  expect(response.ok(), `GetSchedules answered HTTP ${response.status()}`).toBeTruthy();
  const body = (await response.json()) as { data?: ScheduleView[] | null; totalCount?: number };
  return { data: body.data ?? [], totalCount: body.totalCount ?? 0 };
}

/** Deletes every schedule whose name starts with `prefix`; failures are ignored (cleanup). */
export async function deleteSchedulesStartingWith(api: ConsoleApi, prefix: string): Promise<void> {
  const { data } = await searchSchedules(api, prefix);
  for (const schedule of data.filter((item) => item.name?.startsWith(prefix))) {
    await api
      .post(`${SCHEDULER_API}/DeleteSchedule`, { itemId: schedule.itemId })
      .catch(() => undefined);
  }
}
