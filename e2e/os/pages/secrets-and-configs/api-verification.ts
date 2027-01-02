import { type Locator, type Page, expect } from "@playwright/test";
import { openSecretManagement } from "../../../support/os-helpers";

/** The API whose rule the API Verification spec switches (spec #633 §10). */
export const API_VERIFICATION_TEST_API = "os.download.prepare";

const ACTION_TIMEOUT = 30_000;

export async function navigateToApiVerificationFlow(page: Page) {
  await openSecretManagement(page, "api-verification", "API Verification");
  await apiVerificationSettled(page);
}

/** Waits until the list answered: the table, the empty state or the error. */
export async function apiVerificationSettled(page: Page) {
  await expect(
    page
      .getByRole("table")
      .or(page.getByText("No APIs can be protected yet."))
      .or(page.getByRole("button", { name: "Try again" }))
      .first(),
  ).toBeVisible({ timeout: ACTION_TIMEOUT });
}

export async function apiCatalogIsEmpty(page: Page): Promise<boolean> {
  return page.getByText("No APIs can be protected yet.").isVisible();
}

/** Opens API Verification from the sidebar, from a page of the same group so the group is open. */
export async function openApiVerificationFromMenuFlow(page: Page) {
  const nav = page.getByRole("navigation").first();
  // The link, not its text: with the sidebar collapsed (layout-settings saved in the shared
  // session by a narrow-viewport test) the text is zero-width and only the icon shows.
  await nav.getByRole("link", { name: "API Verification", exact: true }).click();
  await expect(page).toHaveURL(/\/secret-management\/api-verification/, {
    timeout: ACTION_TIMEOUT,
  });
  await expect(page.getByRole("heading", { name: "API Verification" }).first()).toBeVisible({
    timeout: ACTION_TIMEOUT,
  });
  await apiVerificationSettled(page);
}

export function apiRow(page: Page, apiName: string): Locator {
  return page.getByRole("row").filter({ has: page.getByText(apiName, { exact: true }) });
}

export function ruleSwitch(page: Page, apiName: string, column: string): Locator {
  return page.getByRole("switch", { name: `${apiName}: ${column}`, exact: true });
}

/** Flips one switch and waits until the row saved (its controls stop waiting) and shows the new state. */
export async function setRuleSwitchFlow(page: Page, apiName: string, column: string, on: boolean) {
  const control = ruleSwitch(page, apiName, column);
  await expect(control).toBeEnabled({ timeout: ACTION_TIMEOUT });
  if ((await control.getAttribute("aria-checked")) === String(on)) return;
  await control.click();
  await expect(control).toHaveAttribute("aria-checked", String(on), { timeout: ACTION_TIMEOUT });
  await expect(control).not.toHaveAttribute("aria-disabled", "true", { timeout: ACTION_TIMEOUT });
}

/** Switches both checks of an API off, which deletes its rule; a no-op when it has none. */
export async function removeRuleFlow(page: Page, apiName: string) {
  for (const column of ["Captcha", "MFA"]) {
    const control = ruleSwitch(page, apiName, column);
    if ((await control.count()) > 0 && (await control.getAttribute("aria-checked")) === "true") {
      await setRuleSwitchFlow(page, apiName, column, false);
    }
  }
}

export async function searchApisFlow(page: Page, text: string) {
  await page.getByPlaceholder("Search APIs").fill(text);
}

export async function pickServiceFlow(page: Page, service: string) {
  await page.getByRole("combobox", { name: "Service" }).click();
  await page.getByRole("option", { name: service, exact: true }).click();
}

/** Enables the one captcha configuration on the Captcha page (a new one starts disabled). */
export async function enableOnlyCaptchaConfigFlow(page: Page) {
  const enable = page.getByRole("button", { name: "Enable", exact: true });
  await expect(enable).toHaveCount(1, { timeout: ACTION_TIMEOUT });
  await enable.click();
  await expect(page.getByRole("heading", { name: "Enable CAPTCHA?" })).toBeVisible();
  await page.getByRole("button", { name: "Yes" }).click();
  await expect(page.getByRole("button", { name: "Disable", exact: true })).toHaveCount(1, {
    timeout: ACTION_TIMEOUT,
  });
}
