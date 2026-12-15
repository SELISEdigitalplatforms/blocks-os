import { expect, test, type Page } from "@playwright/test";
import { openIam, openOsConsole } from "../../../support/os-helpers";

// The tab's Reset and Save sit together in the page header. Since 6e4164cf the Signup tab also
// holds the Sign-in methods card with its own Save, so the header Save is found next to Reset.
const tabHeaderSaveButton = (page: Page) =>
  page.getByRole("button", { name: "Reset" }).locator("..").getByRole("button", { name: "Save" });

export async function navigateToSettingsFlow(page: Page) {
  await openIam(page, "settings", "Auth Configuration");
  await expect(page.getByRole("heading", { name: "Auth Configuration" })).toBeVisible({
    timeout: 30_000,
  });
  // The desktop TabsList is `hidden md:flex` (display:none) on the mobile
  // viewport, which drops its `tab` roles from the accessibility tree
  // entirely — only assert tab visibility on wider viewports.
  const viewport = page.viewportSize();
  if (!viewport || viewport.width >= 768) {
    await expect(page.getByRole("tab", { name: "Auth" })).toBeVisible();
  }
}

export async function switchSettingsTabFlow(page: Page, tabName: string) {
  const tab = page.getByRole("tab", { name: tabName });
  await expect(tab).toBeVisible({ timeout: 8_000 });
  await tab.click();
  await expect(tab).toHaveAttribute("aria-selected", "true");
  return tab;
}

export async function lockoutValidationFlow(page: Page) {
  const lockoutInput = page.getByLabel("Maximum Failed Login Attempts");
  await expect(lockoutInput).toBeVisible({ timeout: 8_000 });
  // Save stays disabled while the form is pristine. Fresh projects often load
  // lockout as 0 already — filling "0" again does not set isDirty. Bump to a
  // valid value first so the subsequent 0 is a real edit.
  await lockoutInput.fill("1");
  const saveButton = page.getByRole("button", { name: "Save" });
  await expect(saveButton).toBeEnabled({ timeout: 10_000 });
  await lockoutInput.fill("0");
  // The form's zod resolver runs on submit only — no onBlur/onChange mode is
  // set — so clicking Save is what surfaces the validation message.
  await expect(saveButton).toBeEnabled({ timeout: 10_000 });
  await saveButton.click();
  // Strict: zero MUST surface the validation error on the lockout field.
  // Scope to that field's own message — a fresh project loads every numeric
  // Auth field as 0, so Save flags all six and a page-wide getByText hits a
  // strict-mode violation. FormControl gives the input id "<id>-form-item"
  // and FormMessage renders as "<id>-form-item-message".
  await expect(lockoutInput).toHaveAttribute("aria-invalid", "true");
  const lockoutInputId = await lockoutInput.getAttribute("id");
  await expect(page.locator(`[id="${lockoutInputId}-message"]`)).toHaveText(
    "Value must be greater than zero.",
  );
}

export async function resetDiscardsEditFlow(page: Page) {
  // The Auth tab's "Access Token Validity" label is rendered as plain
  // sibling text rather than as a programmatic label for its spinbutton,
  // so getByLabel can't see it — target it positionally instead. It's the
  // first spinbutton under the "Token Configurations" heading.
  const accessTokenInput = page.getByRole("spinbutton").first();
  await expect(accessTokenInput).toBeVisible({ timeout: 5_000 });
  const originalValue = await accessTokenInput.inputValue();
  await accessTokenInput.fill("123");

  const resetButton = page.getByRole("button", { name: "Reset" });
  await expect(resetButton).toBeEnabled({ timeout: 10_000 });
  await resetButton.click();

  await expect(accessTokenInput).toHaveValue(originalValue, { timeout: 10_000 });
  await expect(resetButton).toBeDisabled({ timeout: 10_000 });
}

export async function saveValidAuthSettingFlow(page: Page) {
  const lockoutInput = page.getByLabel("Maximum Failed Login Attempts");
  await expect(lockoutInput).toBeVisible({ timeout: 5_000 });
  // The shared project keeps the last run's value, and re-entering the same
  // number leaves the form pristine (Save disabled). Alternate 7 and 8.
  const current = await lockoutInput.inputValue();
  await lockoutInput.fill(current === "7" ? "8" : "7");

  const saveButton = page.getByRole("button", { name: "Save" });
  await expect(saveButton).toBeEnabled({ timeout: 10_000 });
  await saveButton.click();

  // Strict: a successful save MUST surface the confirmation toast.
  // The toast text also gets echoed inside an aria-live status region, so
  // use exact:true to disambiguate from the (slightly different) status
  // span — otherwise strict mode picks both and the assertion fails.
  await expect(
    page.getByText("Authentication settings updated successfully", { exact: true }),
  ).toBeVisible({ timeout: 15_000 });
}

export async function certificateActionsPresentFlow(page: Page) {
  const copyButton = page.getByRole("button", { name: "Copy certificate URL" });
  await expect(copyButton).toBeVisible({ timeout: 5_000 });
  await copyButton.click();
  await expect(page.getByRole("button", { name: "Download certificate" })).toBeVisible();
}

export async function toggleOidcHidesPathsFlow(page: Page) {
  const oidcSwitch = page.getByLabel("OpenID Connect (OIDC)");
  await expect(oidcSwitch).toBeVisible({ timeout: 8_000 });
  const activationPathInput = page.getByLabel("Account Activation Path");
  // Strict: the activation path input MUST be visible when OIDC is on.
  await expect(activationPathInput).toBeVisible({ timeout: 5_000 });

  await oidcSwitch.click();
  // Strict: toggling OIDC off MUST hide the activation path input.
  await expect(activationPathInput).toBeHidden({ timeout: 5_000 });

  const resetButton = page.getByRole("button", { name: "Reset" });
  // Strict: the Reset button MUST become enabled once a setting has changed.
  await expect(resetButton).toBeEnabled({ timeout: 10_000 });
  await resetButton.click();
  // Strict: after reset, the activation path input MUST reappear.
  await expect(activationPathInput).toBeVisible({ timeout: 10_000 });
}

export async function toggleLogoutAndEditRegexFlow(page: Page) {
  const logoutSwitch = page.getByLabel("Logout on Password Change");
  const regexInput = page.getByLabel("Password Strength Regex");
  await expect(logoutSwitch).toBeVisible({ timeout: 8_000 });
  await logoutSwitch.click();
  if (await regexInput.isVisible({ timeout: 3_000 })) {
    await regexInput.fill("^.{8,}$");
  }

  const saveButton = page.getByRole("button", { name: "Save" });
  await expect(saveButton).toBeEnabled({ timeout: 10_000 });
  await saveButton.click();

  // Strict: a successful save MUST surface the confirmation toast.
  await expect(
    page.getByText("IAM configuration updated successfully", { exact: true }),
  ).toBeVisible({ timeout: 15_000 });
}

/**
 * The assign dialogs load their list after opening, and isVisible() does not
 * wait, so the old check often saw no checkbox, toggled nothing, and left Save
 * disabled once Sign Up was already on from an earlier run. Wait for the list
 * (or its empty state) and toggle the first entry, which always differs from
 * what is stored.
 */
async function toggleFirstListedItem(page: Page, emptyText: RegExp) {
  const dialog = page.getByRole("dialog");
  const firstCheckbox = dialog.getByRole("checkbox").first();
  await expect(firstCheckbox.or(dialog.getByText(emptyText))).toBeVisible({ timeout: 15_000 });
  if (await firstCheckbox.isVisible()) {
    await firstCheckbox.click();
  }
}

export async function enableSignupAndAssignRolesFlow(page: Page) {
  const signUpSwitch = page.getByLabel("Sign Up Enabled");
  await expect(signUpSwitch).toBeVisible({ timeout: 8_000 });
  const wasChecked = await signUpSwitch.isChecked();
  if (!wasChecked) {
    await signUpSwitch.click();
  }

  const manageRolesButton = page.getByRole("button", { name: "Manage Roles" });
  if (await manageRolesButton.isVisible({ timeout: 5_000 })) {
    await manageRolesButton.click();
    await expect(page.getByRole("heading", { name: "Assign roles" })).toBeVisible();
    await toggleFirstListedItem(page, /No roles (are )?found/);
    await page.getByRole("button", { name: "Set", exact: true }).click();
  }

  const managePermissionsButton = page.getByRole("button", { name: "Manage Permissions" });
  if (await managePermissionsButton.isVisible({ timeout: 5_000 })) {
    await managePermissionsButton.click();
    // Strict: the assign-permissions dialog MUST open.
    await expect(page.getByRole("heading", { name: "Assign permissions" })).toBeVisible({
      timeout: 8_000,
    });
    await toggleFirstListedItem(page, /No permissions (are )?found/);
    await page.getByRole("button", { name: "Set", exact: true }).click();
  }

  const saveButton = tabHeaderSaveButton(page);
  // Strict: the Save button MUST become enabled once the form is dirty.
  await expect(saveButton).toBeEnabled({ timeout: 10_000 });
  await saveButton.click();

  // Strict: a successful save MUST surface the confirmation toast.
  await expect(page.getByText("Signup settings updated successfully", { exact: true })).toBeVisible(
    { timeout: 15_000 },
  );
}

export async function cancelMultiOrgConfirmationFlow(page: Page) {
  const multiOrgSwitch = page.getByLabel("Multi-Organization Environment");
  const alreadyEnabled = await multiOrgSwitch.isChecked();
  if (alreadyEnabled) return;
  await expect(multiOrgSwitch).toBeVisible({ timeout: 8_000 });
  await multiOrgSwitch.click();
  await expect(
    page.getByRole("heading", { name: "Enable multi-organization mode?" }),
  ).toBeVisible();
  await page.getByRole("button", { name: "Cancel" }).click();
  // Strict: cancelling the confirmation MUST leave the switch unchecked.
  await expect(multiOrgSwitch).not.toBeChecked({ timeout: 5_000 });
}

export async function confirmMultiOrgFlow(page: Page) {
  const multiOrgSwitch = page.getByLabel("Multi-Organization Environment");
  const alreadyEnabled = await multiOrgSwitch.isChecked();
  if (alreadyEnabled) return;
  await expect(multiOrgSwitch).toBeVisible({ timeout: 8_000 });
  await multiOrgSwitch.click();
  await expect(
    page.getByRole("heading", { name: "Enable multi-organization mode?" }),
  ).toBeVisible();
  await page.getByRole("button", { name: "Enable", exact: true }).click();
  // Strict: confirming the dialog MUST flip the switch to checked.
  await expect(multiOrgSwitch).toBeChecked({ timeout: 10_000 });

  await expect(page.getByText("Organization Creation Workflows")).toBeVisible({
    timeout: 10_000,
  });
  const cloudWorkflowSwitch = page.getByLabel("Allow Creation from OS");
  if (await cloudWorkflowSwitch.isVisible({ timeout: 5_000 })) {
    await cloudWorkflowSwitch.click();
  }

  const saveButton = page.getByRole("button", { name: "Save" });
  await expect(saveButton).toBeEnabled({ timeout: 10_000 });
  await saveButton.click();

  // Strict: a successful save MUST surface the confirmation toast.
  await expect(
    page.getByText("Organization configuration updated successfully", { exact: true }),
  ).toBeVisible({ timeout: 15_000 });
  // Now saved and permanent for this (disposable, per-test) project — the
  // toggle MUST be disabled since it can no longer be turned off.
  await expect(multiOrgSwitch).toBeDisabled({ timeout: 10_000 });
}

// Ticket #658: the auto-join card sits after multi-org, reveals the organization
// picker, warns on Default, and sends both fields on Save. The save request is
// answered in the browser so the run never changes IAM state.
export async function signupAutoJoinFlow(page: Page) {
  const multiOrgSwitch = page.getByLabel("Multi-Organization Environment");
  const autoJoinSwitch = page.getByRole("switch", { name: "Add new sign-ups to an organization" });
  await expect(autoJoinSwitch).toBeVisible({ timeout: 10_000 });

  // H1: the new card renders directly after the multi-org card.
  const switchLabels = await page
    .getByRole("switch")
    .evaluateAll((nodes) => nodes.map((node) => node.getAttribute("aria-label")));
  const multiOrgIndex = switchLabels.indexOf("Multi-Organization Environment");
  expect(switchLabels[multiOrgIndex + 1]).toBe("Add new sign-ups to an organization");

  if (!(await multiOrgSwitch.isChecked())) {
    // C1: disabled while multi-org is off.
    await expect(autoJoinSwitch).toBeDisabled();
    return;
  }

  if (!(await autoJoinSwitch.isChecked())) await autoJoinSwitch.click();
  const picker = page.getByRole("combobox", { name: "Organization for new sign-ups" });
  await expect(picker).toBeVisible({ timeout: 5_000 });
  await expect(
    page.getByText("Sign-ups fail if this organization is deleted or disabled."),
  ).toBeVisible();

  // H4/H6: Default is listed first and selecting it shows the warning.
  await picker.click();
  const firstOption = page.getByRole("option").first();
  await expect(firstOption).toHaveText("Default", { timeout: 10_000 });
  await firstOption.click();
  await expect(page.getByText("New users get tenant-wide access")).toBeVisible();

  let savedBody: Record<string, unknown> | undefined;
  await page.route("**/organizations/config", async (route) => {
    if (route.request().method() !== "POST") return route.fallback();
    savedBody = route.request().postDataJSON() as Record<string, unknown>;
    await route.fulfill({ status: 200, json: { isSuccess: true, errors: null } });
  });
  try {
    const saveButton = page.getByRole("button", { name: "Save" });
    await expect(saveButton).toBeEnabled({ timeout: 10_000 });
    await saveButton.click();
    await expect(
      page.getByText("Organization configuration updated successfully", { exact: true }),
    ).toBeVisible({ timeout: 15_000 });
    // H8: one POST carrying the flag and the chosen target.
    expect(savedBody).toMatchObject({
      isSignupAutoJoinEnabled: true,
      signupAutoJoinOrganizationId: "default",
    });
  } finally {
    await page.unroute("**/organizations/config");
  }
}

export async function mobileTabsSwitchFlow(page: Page) {
  const originalViewport = page.viewportSize();
  await page.setViewportSize({ width: 375, height: 800 });
  try {
    await navigateToSettingsFlow(page);

    // The desktop TabsList is `hidden md:flex` (display:none) on this
    // viewport, which drops its `tab` roles from the accessibility tree
    // entirely — so verify the switch via each tab's own content instead
    // of the (unqueryable) tab element's aria-selected.
    const mobileTabSelect = page.getByRole("combobox", { name: "Settings section" });
    await expect(mobileTabSelect).toBeVisible({ timeout: 5_000 });
    await mobileTabSelect.click();
    await page.getByRole("option", { name: "IAM" }).click();
    await expect(page.getByLabel("OpenID Connect (OIDC)")).toBeVisible({ timeout: 10_000 });

    await mobileTabSelect.click();
    await page.getByRole("option", { name: "Signup" }).click();
    await expect(page.getByLabel("Sign Up Enabled")).toBeVisible({ timeout: 10_000 });

    await mobileTabSelect.click();
    await page.getByRole("option", { name: "Organization" }).click();
    await expect(page.getByLabel("Multi-Organization Environment")).toBeVisible({
      timeout: 10_000,
    });

    await mobileTabSelect.click();
    await page.getByRole("option", { name: "Auth" }).click();
    await expect(page.getByLabel("Maximum Failed Login Attempts")).toBeVisible({
      timeout: 10_000,
    });
  } finally {
    if (originalViewport) {
      await page.setViewportSize(originalViewport);
    }
  }
}

// Ticket #749 (spec §10.1): the disabled-organization sign-in toggle sits directly below the
// auto-join card (H1). With multi-org off it is disabled and its tooltip says why (C1). The
// spec's runner assumes multi-org off; when the shared project already has multi-org on, the
// enabled branch checks H3 (a change marks the form dirty) and H4 (the save body carries the
// value) with the save answered in the browser, so IAM state never changes.
export async function disabledOrgSignInToggleFlow(page: Page) {
  const label = "Allow sign-in when all of a user's organizations are disabled";
  const multiOrgSwitch = page.getByLabel("Multi-Organization Environment");
  const toggle = page.getByRole("switch", { name: label });
  await expect(toggle).toBeVisible({ timeout: 10_000 });

  // H1: multi-org, then auto-join, then this toggle.
  const switchLabels = await page
    .getByRole("switch")
    .evaluateAll((nodes) => nodes.map((node) => node.getAttribute("aria-label")));
  const autoJoinIndex = switchLabels.indexOf("Add new sign-ups to an organization");
  expect(autoJoinIndex).toBeGreaterThan(switchLabels.indexOf("Multi-Organization Environment"));
  expect(switchLabels[autoJoinIndex + 1]).toBe(label);

  const multiOrgOn = await multiOrgSwitch.isChecked();
  test.info().annotations.push({
    type: "749-disabled-org-toggle",
    description: multiOrgOn
      ? "multi-org on: H3, H4 (save answered in the browser)"
      : "multi-org off: C1",
  });
  if (!multiOrgOn) {
    // C1: disabled, with the reason on hover.
    await expect(toggle).toBeDisabled();
    await toggle.locator("xpath=..").hover();
    await expect(page.getByRole("tooltip")).toHaveText("Turn on multi-organization first.", {
      timeout: 5_000,
    });
    return;
  }

  // Multi-org is on for this project: H3 and H4 with a browser-answered save.
  await expect(toggle).toBeEnabled();
  const wasChecked = await toggle.isChecked();
  await toggle.click();
  await expect(toggle).toBeChecked({ checked: !wasChecked });
  const saveButton = tabHeaderSaveButton(page);
  await expect(saveButton).toBeEnabled({ timeout: 10_000 });

  let savedBody: Record<string, unknown> | undefined;
  await page.route("**/organizations/config", async (route) => {
    if (route.request().method() !== "POST") return route.fallback();
    savedBody = route.request().postDataJSON() as Record<string, unknown>;
    await route.fulfill({ status: 200, json: { isSuccess: true, errors: null } });
  });
  try {
    await saveButton.click();
    await expect(
      page.getByText("Organization configuration updated successfully", { exact: true }),
    ).toBeVisible({ timeout: 15_000 });
    expect(savedBody).toMatchObject({ allowNoOrgSignInForDisabledOrganizations: !wasChecked });
  } finally {
    await page.unroute("**/organizations/config");
  }
}

// Ticket #749 (spec §10.1 step 4): after login the console still renders, without the
// disabled-organization message (H9, C6).
export async function consoleWithoutDisabledOrgMessageFlow(page: Page) {
  await page.goto(`${new URL(page.url()).origin}/app/console`);
  await openOsConsole(page);
  await expect(page.getByText("Organization disabled", { exact: true })).toHaveCount(0);
  await expect(
    page.getByText("Your organization is disabled. Please contact your administrator or support."),
  ).toHaveCount(0);
}

// ---------------------------------------------------------------- #414: email-first switch (story #409 rule 9)

export const EMAIL_FIRST_SWITCH_LABEL = "Ask for the email first on the IAM login page";
export const EMAIL_DOMAIN_SSO_SECTION = "Email-domain SSO routing";

/** The IAM settings this ticket's runs change and must put back (C20, T14). */
export type IamSettingsTarget = {
  emailFirstSignIn: boolean;
  isOidcEnabled: boolean;
  accountActionBaseUrl: string;
  useAccountActionBaseUrlAsDefault: boolean;
};

const AUTH_CONFIG_URL = /\/auth\/config\/?(\?.*)?$/i;

const readField = (raw: Record<string, unknown>, camel: string) =>
  raw[camel] ?? raw[camel.charAt(0).toUpperCase() + camel.slice(1)];

/** Reads the four values from an auth/config body, camel- or PascalCase (as normalize-auth-config.ts). */
export function iamSettingsFromAuthConfig(body: unknown): IamSettingsTarget {
  const root = (body ?? {}) as Record<string, unknown>;
  const raw = ((readField(root, "data") as Record<string, unknown> | undefined) ?? root) as Record<
    string,
    unknown
  >;
  return {
    emailFirstSignIn: readField(raw, "emailFirstSignIn") === true,
    isOidcEnabled: readField(raw, "isOidcEnabled") === true,
    accountActionBaseUrl: String(readField(raw, "accountActionBaseUrl") ?? ""),
    useAccountActionBaseUrlAsDefault: readField(raw, "useAccountActionBaseUrlAsDefault") === true,
  };
}

const DROPPED_HEADERS = /^(cookie|host|content-length|accept-encoding|connection|sec-.*|:.*)$/i;

/**
 * Reloads Settings and reads the stored IAM settings as the page loads them. The console's own
 * `GET …/auth/config` is the signal that the page has loaded and gives the URL and headers; the body
 * comes from a fresh call with them (headers minus DROPPED_HEADERS, never logged): the browser can
 * release the intercepted body once the page goes on (post-merge E2E of #414, 2026-12-15:
 * "No resource with given identifier found"), as fixed for #407 in platform-banners.
 */
export async function readAuthConfigOnLoadFlow(page: Page): Promise<IamSettingsTarget> {
  const loaded = page.waitForResponse(
    (response) =>
      response.request().method() === "GET" &&
      AUTH_CONFIG_URL.test(response.url()) &&
      response.status() === 200,
    { timeout: 30_000 },
  );
  await page.reload({ waitUntil: "domcontentloaded" });
  const request = (await loaded).request();
  const headers: Record<string, string> = {};
  for (const [key, value] of Object.entries(await request.allHeaders())) {
    if (!DROPPED_HEADERS.test(key)) headers[key] = value;
  }
  const fresh = await page.request.get(request.url(), { headers });
  expect(fresh.status(), `GET auth/config HTTP ${fresh.status()}`).toBe(200);
  const settings = iamSettingsFromAuthConfig(await fresh.json());
  await expect(page.getByRole("heading", { name: "Auth Configuration" })).toBeVisible({
    timeout: 30_000,
  });
  return settings;
}

/** The next `POST …/auth/config` body the console sends. */
export function nextAuthConfigSave(page: Page, timeout = 30_000) {
  return page
    .waitForRequest(
      (request) => request.method() === "POST" && AUTH_CONFIG_URL.test(request.url()),
      {
        timeout,
      },
    )
    .then((request) => request.postDataJSON() as Record<string, unknown>);
}

export const oidcSwitch = (page: Page) => page.getByLabel("OpenID Connect (OIDC)");
export const emailFirstSwitch = (page: Page) =>
  page.getByRole("switch", { name: EMAIL_FIRST_SWITCH_LABEL });
export const emailDomainSsoSection = (page: Page) =>
  page.getByText(EMAIL_DOMAIN_SSO_SECTION, { exact: true });

async function isChecked(locator: ReturnType<Page["getByRole"]>) {
  return (await locator.getAttribute("aria-checked")) === "true";
}

/** Sets a switch to the wanted value (clicks only when it differs). */
export async function setSwitchFlow(locator: ReturnType<Page["getByRole"]>, on: boolean) {
  await expect(locator).toBeVisible({ timeout: 10_000 });
  if ((await isChecked(locator)) !== on) await locator.click();
  await expect(locator).toHaveAttribute("aria-checked", String(on));
}

/** Saves the IAM tab when it has unsaved changes; returns the body sent, or null when pristine. */
export async function saveIamTabIfDirtyFlow(page: Page) {
  const save = tabHeaderSaveButton(page);
  if (!(await save.isEnabled())) return null;
  const sent = nextAuthConfigSave(page);
  await save.click();
  const body = await sent;
  await expect(page.getByText("IAM configuration updated successfully").first()).toBeVisible({
    timeout: 15_000,
  });
  return body;
}

/** Saves the IAM tab (must be dirty) and returns the body sent. */
export async function saveIamTabFlow(page: Page) {
  await expect(tabHeaderSaveButton(page)).toBeEnabled({ timeout: 10_000 });
  const body = await saveIamTabIfDirtyFlow(page);
  expect(body, "IAM tab save request").not.toBeNull();
  return body as Record<string, unknown>;
}

/** Sets the Account Action Base URL and "Use as default" (OIDC off only: both are hidden or read-only while on). */
export async function setAccountActionBaseUrlFlow(
  page: Page,
  { accountActionBaseUrl, useAccountActionBaseUrlAsDefault }: IamSettingsTarget,
) {
  const input = page.locator('input[name="accountActionBaseUrl"]');
  await expect(input).toBeEditable({ timeout: 10_000 });
  const typed = accountActionBaseUrl.replace(/^https?:\/\//i, "");
  if ((await input.inputValue()) !== typed) await input.fill(typed);
  await setSwitchFlow(
    page.getByRole("switch", { name: "Use account action base URL as default" }),
    useAccountActionBaseUrlAsDefault,
  );
}

/**
 * Puts the IAM settings back to `target` (#414 Part B cleanup, Part D pre-clean and cleanup).
 * Navigates afresh (drops open dialogs and unsaved edits); the switch can only be written while
 * OIDC is on, so: OIDC on (unsaved) if off, switch → target, Save if dirty; then, if the target
 * has OIDC off: OIDC off, base URL and "Use as default" → target (IAM replaces the base URL while
 * OIDC is on), Save if dirty.
 */
export async function restoreIamSettingsFlow(page: Page, target: IamSettingsTarget) {
  await navigateToSettingsFlow(page);
  await switchSettingsTabFlow(page, "IAM");
  await setSwitchFlow(oidcSwitch(page), true);
  await setSwitchFlow(emailFirstSwitch(page), target.emailFirstSignIn);
  await saveIamTabIfDirtyFlow(page);
  if (!target.isOidcEnabled) {
    await setSwitchFlow(oidcSwitch(page), false);
    await setAccountActionBaseUrlFlow(page, target);
    await saveIamTabIfDirtyFlow(page);
  }
}
