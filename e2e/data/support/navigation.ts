import { expect, type Page } from "@playwright/test";
import { openSharedProjectDashboard } from "./suite-helpers";
import { e2eBaseUrl } from "./env";
import { dismissSessionConflictIfPresent } from "./session-conflict";
import { dataDashboardReadyLocator } from "./create-and-delete-project";

/**
 * Land on the shared suite project's dashboard (unified console Overview).
 *
 * Prefers the data-setup fixture. Falls back to clicking an environment chip
 * on the console when no fixture exists (e.g. isolated debugging).
 */
export async function openEnvironment(
  page: Page,
  name: string | RegExp = /Development/,
): Promise<void> {
  try {
    await openSharedProjectDashboard(page);
    return;
  } catch {
    // Fall through to console chip click.
  }

  await page.goto(`${e2eBaseUrl()}/app/console`, { waitUntil: "domcontentloaded" });
  await dismissSessionConflictIfPresent(page);
  const envButton = page.getByRole("button", { name }).first();
  // Drift 6e387ec2 / 3ca016a8: the dashboard is the unified console Overview (no "Project Details" heading).
  const detailsHeading = dataDashboardReadyLocator(page);

  let reached = false;
  for (let attempt = 0; attempt < 3 && !reached; attempt++) {
    await envButton.click();
    reached = await detailsHeading
      .waitFor({ state: "visible", timeout: 10_000 })
      .then(() => true)
      .catch(() => false);
  }

  await expect(detailsHeading).toBeVisible({ timeout: 10_000 });
}

/**
 * Clicks a Data area sidebar link ("Data Gateway", "Storage").
 *
 * Drift 6e387ec2 (PR #3, data runs from blocks-os-net-react; cut-over 3ca016a8 / PR #30): the unified
 * console's sidebar groups these links under a collapsible "Data" item, so expand it when the link
 * is not shown yet.
 */
export async function clickDataAreaLink(
  page: Page,
  name: "Data Gateway" | "Storage",
): Promise<void> {
  const link = page.getByRole("link", { name, exact: true }).first();
  if (!(await link.isVisible().catch(() => false))) {
    await page.getByRole("navigation").getByRole("button", { name: "Data", exact: true }).click();
  }
  await expect(link).toBeVisible({ timeout: 15_000 });
  await link.click();
}
