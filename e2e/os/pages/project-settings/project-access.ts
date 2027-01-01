import { expect, type Locator, type Page, type Route } from "@playwright/test";
import { buildProjectRouteUrl, gotoE2e } from "../../../support/navigation";
import { readOsProject } from "../../../support/os-project";

/**
 * Page object of the owner's "Project access" card and of a member's console (SPEC37 §10).
 * Next to people.ts; the person page is opened with its flows.
 */

export async function verifyCardForPendingPersonFlow(page: Page) {
  await expect(page.getByRole("heading", { name: "Project access" })).toBeVisible({
    timeout: 30_000,
  });
  await expect(page.getByText(/would see no menus yet/)).toBeVisible({ timeout: 15_000 });
  await expect(page.getByText(/applies as soon as .+ accepts the invitation/)).toBeVisible();
  await expect(page.getByRole("button", { name: /Environments/ }).first()).toBeVisible();
  await expect(page.getByRole("button", { name: "All console menus" })).toBeVisible();
}

export async function searchMenusFlow(page: Page, text: string) {
  await page.getByRole("searchbox", { name: "Find a menu or an action" }).fill(text);
}

export async function clearSearchFlow(page: Page) {
  await page.getByRole("searchbox", { name: "Find a menu or an action" }).fill("");
  await expect(page.getByRole("button", { name: "All console menus" })).toBeVisible();
}

/** A row of the menu list: the button whose first text is exactly the menu name. */
export const menuRow = (page: Page, name: string): Locator =>
  page
    .getByRole("button")
    .filter({ has: page.getByText(name, { exact: true }) })
    .first();

export async function openMenuFlow(page: Page, name: string) {
  await menuRow(page, name).click();
  await expect(page.getByRole("heading", { name, exact: true })).toBeVisible();
}

export const cell = (page: Page, action: string, environment: string): Locator =>
  page.getByRole("checkbox", { name: `${action} in ${environment}` });

export async function saveChangesFlow(page: Page) {
  const saved = page.waitForResponse(
    (response) =>
      /\/ProjectAccess\/Save/i.test(response.url()) && response.request().method() === "POST",
  );
  await page.getByRole("button", { name: "Save changes" }).click();
  expect((await saved).status()).toBe(200);
  await expect(page.getByText("Saved. Takes effect within 30 seconds.")).toBeVisible({
    timeout: 15_000,
  });
}

export async function setAllConsoleMenusFlow(page: Page, environment: string, level: string) {
  await page.getByRole("button", { name: "All console menus" }).click();
  await page.getByRole("combobox", { name: `All console menus in ${environment}` }).click();
  await page.getByRole("option", { name: level, exact: true }).click();
}

/** The menu list scrolls with the mouse wheel inside its own pane on a wide screen. */
export async function expectMenuListScrolls(page: Page) {
  const list = page.getByRole("button", { name: "All console menus" });
  const scrollTop = () =>
    list.evaluate((element) => {
      let pane = element.parentElement;
      while (pane && getComputedStyle(pane).overflowY !== "auto") pane = pane.parentElement;
      return pane?.scrollTop ?? 0;
    });
  await list.hover();
  await page.mouse.wheel(0, 200);
  await expect.poll(scrollTop).toBeGreaterThan(0);
  await page.mouse.wheel(0, -1000);
  await expect.poll(scrollTop).toBe(0);
}

export async function expectNoSidewaysScroll(page: Page) {
  const overflow = await page.evaluate(
    () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
  );
  expect(overflow).toBeLessThanOrEqual(1);
}

/** Part B: the console of a member whose access is simulated (D7). */
export interface SimulatedAccess {
  grants: string[];
}

/**
 * Answers `GetMyAccess` as for a member with `grants` in every environment of the project, owner
 * "Test Owner". The rest of the console is real.
 */
export async function simulateMemberAccess(page: Page, access: SimulatedAccess) {
  await page.route(/\/api\/(os\/)?People\/GetMyAccess/i, async (route: Route) => {
    let response: Awaited<ReturnType<Route["fetch"]>>;
    try {
      response = await route.fetch();
    } catch {
      // The test ended (or the page closed) while a look-up was in flight: `unroute` does not
      // wait for running handlers, and an unhandled error here fails the NEXT test of the worker.
      await route.abort().catch(() => undefined);
      return;
    }
    const body = (await response.json()) as {
      environmentAccess?: Record<string, string[]>;
      environments?: string[];
    };
    const tenants = new Set([
      ...Object.keys(body.environmentAccess ?? {}),
      ...(body.environments ?? []),
    ]);
    const environmentAccess = Object.fromEntries(
      [...tenants].map((tenant) => [tenant, access.grants]),
    );
    await route.fulfill({
      response,
      json: {
        ...body,
        isOwner: false,
        role: "contributor",
        ownerName: "Test Owner",
        environmentAccess,
      },
    });
  });
}

export async function stopSimulatingMemberAccess(page: Page) {
  await page.unroute(/\/api\/(os\/)?People\/GetMyAccess/i);
}

export async function openEnvironmentRoute(page: Page, route: string) {
  const fixture = readOsProject();
  if (!fixture?.itemId) throw new Error("Missing fixtures/os-project.json — run os-setup first.");
  await gotoE2e(page, buildProjectRouteUrl(fixture.itemId, route));
}
