import { type Locator, type Page, expect } from "@playwright/test";
import { openSecretManagement } from "../../../support/os-helpers";

/** Spec blocks-os#653 §10 (story #590): the reCAPTCHA v3 section of the Captcha page. */
const ACTION_TIMEOUT = 30_000;

export const RECAPTCHA_V3_NOTE =
  "reCAPTCHA v3 applies only to APIs that need a captcha under API Verification. Sign-in and account pages keep using the reCAPTCHA v2 or hCaptcha configuration.";
export const THRESHOLD_HELP = "0.0 accepts almost everyone, 1.0 is the strictest. Start with 0.5.";
export const THRESHOLD_ERROR = "Enter a number from 0.0 to 1.0.";

export function recaptchaV3Section(page: Page): Locator {
  return page.getByRole("region", { name: "reCAPTCHA v3", exact: true });
}

function setUpButton(page: Page): Locator {
  return recaptchaV3Section(page).getByRole("button", { name: "Set up reCAPTCHA v3", exact: true });
}

function deleteButton(page: Page): Locator {
  return recaptchaV3Section(page).getByRole("button", { name: "Delete reCAPTCHA v3", exact: true });
}

function badge(page: Page, text: "On" | "Off"): Locator {
  return recaptchaV3Section(page).getByText(text, { exact: true });
}

export async function navigateToRecaptchaV3Flow(page: Page) {
  await openSecretManagement(page, "captcha", "Captcha");
  await recaptchaV3Settled(page);
}

/** Waits until the section answered: not set up, or saved settings with their badge. */
export async function recaptchaV3Settled(page: Page) {
  await expect(recaptchaV3Section(page)).toBeVisible({ timeout: ACTION_TIMEOUT });
  await expect(setUpButton(page).or(badge(page, "Off")).or(badge(page, "On")).first()).toBeVisible({
    timeout: ACTION_TIMEOUT,
  });
}

/** Deletes the v3 settings when there are any (an earlier run's, or this run's cleanup). */
export async function deleteRecaptchaV3IfPresentFlow(page: Page) {
  await recaptchaV3Settled(page);
  if ((await deleteButton(page).count()) === 0) return;
  await deleteButton(page).click();
  const dialog = page.getByRole("dialog");
  await expect(
    dialog.getByRole("heading", { name: "Delete reCAPTCHA v3 settings?" }),
  ).toBeVisible();
  await dialog.getByRole("button", { name: "Yes, delete", exact: true }).click();
  await expect(dialog).toBeHidden({ timeout: ACTION_TIMEOUT });
  await expect(setUpButton(page)).toBeVisible({ timeout: ACTION_TIMEOUT });
}

export async function expectRecaptchaV3NotSetUpFlow(page: Page) {
  await expect(
    recaptchaV3Section(page).getByText(RECAPTCHA_V3_NOTE, { exact: true }),
  ).toBeVisible();
  await expect(setUpButton(page)).toBeVisible({ timeout: ACTION_TIMEOUT });
}

export async function openRecaptchaV3SetUpFlow(page: Page) {
  await setUpButton(page).click();
  await expect(
    page.getByRole("dialog").getByRole("heading", { name: "Set up reCAPTCHA v3" }),
  ).toBeVisible();
}

export function thresholdField(page: Page): Locator {
  return page.getByRole("dialog").getByRole("spinbutton", { name: /threshold/i });
}

/** The set-up dialog offers 0.5 with its help text and refuses 1.1 at the field. */
export async function expectThresholdDefaultAndErrorFlow(page: Page) {
  const dialog = page.getByRole("dialog");
  await expect(thresholdField(page)).toHaveValue("0.5");
  await expect(dialog.getByText(THRESHOLD_HELP, { exact: true })).toBeVisible();
  await thresholdField(page).fill("1.1");
  await expect(dialog.getByText(THRESHOLD_ERROR, { exact: true })).toBeVisible({
    timeout: ACTION_TIMEOUT,
  });
}

export async function saveRecaptchaV3SetUpFlow(
  page: Page,
  siteKey: string,
  secret: string,
  threshold: string,
) {
  const dialog = page.getByRole("dialog");
  await dialog.getByPlaceholder("Enter site key").fill(siteKey);
  await dialog.getByPlaceholder("Enter secret key").fill(secret);
  await thresholdField(page).fill(threshold);
  const save = dialog.getByRole("button", { name: "Save", exact: true });
  await expect(save).toBeEnabled({ timeout: ACTION_TIMEOUT });
  await save.click();
  await expect(dialog).toBeHidden({ timeout: ACTION_TIMEOUT });
}

/** Off, the site key masked, a configured secret and the threshold as shown. */
export async function expectRecaptchaV3SavedFlow(page: Page, siteKey: string, threshold: string) {
  const section = recaptchaV3Section(page);
  await expect(badge(page, "Off")).toBeVisible({ timeout: ACTION_TIMEOUT });
  await expect(section.getByText(siteKey, { exact: true })).toHaveCount(0);
  await expect(section.getByText("*".repeat(30), { exact: true })).toBeVisible();
  await expect(section.getByText("Configured", { exact: true })).toBeVisible();
  await expect(section.getByText(threshold, { exact: true })).toBeVisible();
}

/** Edit with the secret field left empty: only the threshold changes. */
export async function editRecaptchaV3ThresholdFlow(page: Page, threshold: string) {
  await recaptchaV3Section(page)
    .getByRole("button", { name: "Edit reCAPTCHA v3", exact: true })
    .click();
  const dialog = page.getByRole("dialog");
  await expect(dialog.getByRole("heading", { name: "Edit reCAPTCHA v3" })).toBeVisible();
  await expect(dialog.getByPlaceholder("Leave blank to keep the current secret")).toHaveValue("");
  await thresholdField(page).fill(threshold);
  const update = dialog.getByRole("button", { name: "Update Changes", exact: true });
  await expect(update).toBeEnabled({ timeout: ACTION_TIMEOUT });
  await update.click();
  await expect(dialog).toBeHidden({ timeout: ACTION_TIMEOUT });
}

/** Opens the switch-on dialog, waits for the text about the affected APIs, and cancels. Never switches v3 on. */
export async function openSwitchOnAndCancelFlow(page: Page) {
  await recaptchaV3Section(page)
    .getByRole("button", { name: "Enable reCAPTCHA v3", exact: true })
    .click();
  const dialog = page.getByRole("dialog");
  await expect(dialog.getByRole("heading", { name: "Enable reCAPTCHA v3?" })).toBeVisible();
  await expect(
    dialog
      .getByText(
        /APIs? needs? a captcha\. From the next call, (its|their) apps must send a reCAPTCHA v3 token/,
      )
      .or(dialog.getByText("No API needs a captcha at the moment.", { exact: true }))
      .first(),
  ).toBeVisible({ timeout: ACTION_TIMEOUT });
  await dialog.getByRole("button", { name: "Cancel", exact: true }).click();
  await expect(dialog).toBeHidden({ timeout: ACTION_TIMEOUT });
  await expect(badge(page, "Off")).toBeVisible();
}

/** Opens Archive for the active secret "captcha-v3" and expects it named as used by the v3 settings; cancels. */
export async function expectArchiveNamesRecaptchaV3Flow(page: Page) {
  await openSecretManagement(page, "secret", "Secret");
  await page.getByPlaceholder("Search by name or ID").first().fill("captcha-v3");
  const actions = page.getByRole("button", { name: "Actions for captcha-v3", exact: true });
  await expect(actions).toHaveCount(1, { timeout: ACTION_TIMEOUT });
  await actions.click();
  await page.getByRole("menuitem", { name: "Archive", exact: true }).click();
  const dialog = page.getByRole("dialog");
  await expect(dialog.getByRole("heading", { name: "Archive captcha-v3?" })).toBeVisible();
  await expect(dialog.getByText("CAPTCHA — Google reCAPTCHA v3", { exact: true })).toBeVisible({
    timeout: ACTION_TIMEOUT,
  });
  await dialog.getByRole("button", { name: "Cancel", exact: true }).click();
  await expect(dialog).toBeHidden({ timeout: ACTION_TIMEOUT });
}
