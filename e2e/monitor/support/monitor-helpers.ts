import { type Locator, type Page, expect } from "@playwright/test";
import { buildProjectRouteUrl } from "../../support/navigation";
import { readOsProject } from "../../support/os-project";
import { openSharedProjectDashboard } from "../../support/suite-helpers";

/** A monitor details page: /app/:itemId/monitor/monitor/:id (the list is .../monitor/monitor). */
export const MONITOR_DETAILS_URL = /\/monitor\/monitor\/[^/]+$/;

/** `/app/:itemId/monitor/<sub>` of the shared suite project (monitor area of the merged console). */
export function monitorAreaUrl(sub: string): string {
  const fixture = readOsProject();
  if (!fixture?.itemId) {
    throw new Error(
      "Missing fixtures/os-project.json (or itemId) — run the os-setup project first " +
        "(os/tests/suite/suite.setup.spec.ts).",
    );
  }
  return buildProjectRouteUrl(fixture.itemId, `monitor/${sub.replace(/^\//, "")}`);
}

/**
 * Opens the shared project (so the console has it selected), then a page of the monitor area by
 * URL. The merged side nav nests the monitor entries under a collapsible "Monitor" section, so
 * the helpers go by URL; the side-menu itself is checked in the alert-recipients spec.
 */
export async function openMonitorArea(page: Page, sub: string) {
  await openSharedProjectDashboard(page);
  await page.goto(monitorAreaUrl(sub), { waitUntil: "domcontentloaded" });
}

export async function waitForRowsLoaded(page: Page) {
  await expect(page.locator(".animate-pulse").first())
    .toBeHidden({ timeout: 30000 })
    .catch(() => null);
  await expect(async () => {
    const rows = page.getByRole("row");
    const count = await rows.count();
    if (count <= 1) {
      await expect(page.getByText("No results.")).toBeVisible({ timeout: 500 });
      return;
    }
    await expect(rows.nth(1)).toContainText(/[^\s]/, { timeout: 500 });
  }).toPass({ timeout: 30000 });
}

export async function ensureMonitorExists(page: Page) {
  await waitForRowsLoaded(page);
  const myMonitorsTab = page.getByRole("tab", { name: "My monitors" });
  if (await myMonitorsTab.isVisible({ timeout: 5000 }).catch(() => false)) {
    await myMonitorsTab.click();
    await waitForRowsLoaded(page);
  }
  if (
    !(await page
      .getByText("No results.")
      .isVisible()
      .catch(() => false))
  ) {
    return;
  }
  await page.getByTestId("add-monitor-button").click();
  await expect(page.getByRole("heading", { name: "Add monitor" })).toBeVisible();
  await page.getByLabel("Name").fill(`e2e-shared-${Date.now()}`);
  await page
    .getByPlaceholder("Enter URL to monitor")
    .fill(`https://example.com/health-${Date.now()}`);
  const saveButton = page.getByRole("button", { name: "Save" });
  // Save is disabled until the form is valid. A forced click on a disabled Save did nothing and the
  // failure surfaced 15 s later as a missing toast (r1-full-baseline), so wait for it to enable.
  await expect(saveButton).toBeEnabled({ timeout: 10_000 });
  await saveButton.click();
  try {
    await page.waitForURL(MONITOR_DETAILS_URL, { timeout: 5000 });
    await page.goto(page.url().replace(/\/monitor\/monitor\/[^/]+$/, "/monitor/monitor"));
    await waitForRowsLoaded(page);
  } catch {
    await expect(page.getByText("Monitor successfully created.", { exact: true })).toBeVisible({
      timeout: 15000,
    });
    await waitForRowsLoaded(page);
  }
}

export async function getRowActionButton(page: Page) {
  await waitForRowsLoaded(page);
  const rows = page.getByRole("row");
  const count = await rows.count();
  for (let r = 1; r < count; r++) {
    const row = rows.nth(r);
    await row.hover({ timeout: 1000 }).catch(() => null);
    const actionButton = row.locator('[aria-haspopup="menu"]').first();
    if (await actionButton.isVisible({ timeout: 2000 }).catch(() => false)) {
      return actionButton;
    }
  }
  return null;
}

/**
 * Opens a row's actions menu and waits until it is open. A click that lands while the list is
 * still re-rendering after a reload or a pause/resume refetch can be lost (the menu never opens,
 * and a following `menuitem` click would wait for the whole test timeout), so click again until
 * the menu shows. Never clicks an already open menu, which would close it.
 */
export async function openRowActionMenu(page: Page, trigger: Locator): Promise<Locator> {
  const menu = page.getByRole("menu");
  await expect(async () => {
    if (!(await menu.isVisible())) {
      await trigger.click({ timeout: 5_000 });
    }
    await expect(menu).toBeVisible({ timeout: 2_000 });
  }).toPass({ timeout: 30_000 });
  return menu;
}

export async function openFirstMonitor(page: Page) {
  await waitForRowsLoaded(page);
  const firstRow = page.getByRole("row").nth(1);

  for (let attempt = 1; attempt <= 3; attempt++) {
    await firstRow.click();
    try {
      await expect(page).toHaveURL(MONITOR_DETAILS_URL, { timeout: 5000 });
      return;
    } catch (error) {
      if (attempt === 3) throw error;
    }
  }
}

/**
 * Opens the first monitor in the list whose details page offers "Open Alert recipients", i.e. an
 * editable monitor (#256 Q10 hides recipients on Infrastructure and Blocks services details).
 * "My monitors" also lists Infrastructure monitors, so row 1 is not always editable.
 * Returns the opened monitor's name. Tries at most `maxRows` rows.
 */
export async function openFirstEditableMonitor(page: Page, maxRows = 10): Promise<string> {
  await waitForRowsLoaded(page);
  const listUrl = page.url();
  const rows = page.getByRole("row");
  const count = Math.min(await rows.count(), maxRows + 1);
  for (let r = 1; r < count; r++) {
    const cell = rows.nth(r).locator("td").first();
    const name = (await cell.innerText()).trim();
    await cell.click();
    await expect(page).toHaveURL(MONITOR_DETAILS_URL, { timeout: 15_000 });
    await expect(page.getByRole("heading", { name, exact: true })).toBeVisible({
      timeout: 15_000,
    });
    const editable = await page
      .getByRole("link", { name: "Open Alert recipients" })
      .waitFor({ state: "visible", timeout: 10_000 })
      .then(() => true)
      .catch(() => false);
    if (editable) return name;
    await page.goto(listUrl, { waitUntil: "domcontentloaded" });
    await waitForRowsLoaded(page);
  }
  throw new Error(`None of the first ${maxRows} monitors in the list is editable.`);
}

/** Open the shared suite project, then the Monitor list (/app/:itemId/monitor/monitor). */
export async function openMonitorList(page: Page) {
  await openMonitorArea(page, "monitor");

  await expect(page.getByRole("heading", { name: "Monitor" })).toBeVisible({ timeout: 30_000 });

  await ensureMonitorExists(page);
}
