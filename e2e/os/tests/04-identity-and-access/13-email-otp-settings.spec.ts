import type { Page, Request } from "@playwright/test";
import { test, expect } from "../../../support/test-base";
import {
  EMAIL_OTP_TEXT,
  EMAIL_OTP_TIMEOUT,
  emailOtpSignInSwitch,
  emailOtpSignUpSwitch,
  expectNoHorizontalScrollFlow,
  isLoginPolicyRead,
  isSignupSettingsRead,
  openSignupTabFlow,
  readEmailOtpStateFlow,
  refuseLoginPolicySaveFlow,
  reloadSignupTabFlow,
  restoreEmailOtpStateFlow,
  saveSignInMethodsFlow,
  saveSignupTabFlow,
  setSwitchFlow,
  signInMethodSwitch,
  signInMethodsSaveButton,
  signUpEnabledSwitch,
  stripEmailOtpFieldsFromReadsFlow,
  type EmailOtpState,
} from "../../pages/identity-and-access/settings";
import {
  SCREENSHOT_THEMES,
  applyTheme,
  attachScreenshot,
} from "../../pages/identity-and-access/user-status";

// os#643 — email code (OTP) sign-up and sign-in switches on Settings → Signup (spec §10).
//
// Needs blocks-iam#822 on dev. Only the two new switches are ever saved, and both are put back to
// the values recorded at the start in `finally`. Embedded login, Password and Social are changed
// on screen only and dropped with a reload: the project is shared.

const DESKTOP = { width: 1280, height: 800 };
const MOBILE = { width: 375, height: 800 };
const ACTION_TIMEOUT = EMAIL_OTP_TIMEOUT;
const MANAGE_ROLES = "Manage Roles";

const switchNames = (page: Page) =>
  page.getByRole("switch").evaluateAll((nodes) => nodes.map((n) => n.getAttribute("aria-label")));

/** H1, H2: the new switches sit in their places, with their English text. */
async function expectPlacesAndText(page: Page) {
  const names = await switchNames(page);
  const signUpIndex = names.indexOf("Sign Up Enabled");
  expect(signUpIndex).toBeGreaterThanOrEqual(0);
  expect(names[signUpIndex + 1]).toBe(EMAIL_OTP_TEXT.signUpLabel);
  const socialIndex = names.indexOf("Social");
  expect(socialIndex).toBeGreaterThanOrEqual(0);
  expect(names[socialIndex + 1]).toBe(EMAIL_OTP_TEXT.signInLabel);
  await expect(page.getByText(EMAIL_OTP_TEXT.signUpDescription, { exact: true })).toBeVisible();
  await expect(page.getByText(EMAIL_OTP_TEXT.signInHint, { exact: true })).toBeVisible();
}

test.describe("email code (OTP) switches (#643)", () => {
  test.use({ viewport: DESKTOP, actionTimeout: ACTION_TIMEOUT });

  test("Signup tab: email code sign-up and sign-in save, reload, reset and warn", async ({
    page,
  }) => {
    test.setTimeout(300_000);
    let recorded: EmailOtpState | undefined;

    try {
      await test.step("1. Open Settings → Signup and record both switches", async () => {
        await openSignupTabFlow(page);
        recorded = await readEmailOtpStateFlow(page);
        test.info().annotations.push({
          type: "643-recorded",
          description: `sign-up ${recorded.signUp}, sign-in ${recorded.signIn}`,
        });
      });

      await test.step("2. Places and English text (H1, H2)", async () => {
        await expectPlacesAndText(page);
      });

      await test.step("3. Turn on Email code sign-up and save (H4, H6, H7, H8, C7)", async () => {
        if (recorded?.signUp) {
          // A previous run left it on: turn it off first so turning it on is a real change.
          await setSwitchFlow(emailOtpSignUpSwitch(page), false);
          await saveSignupTabFlow(page);
          await reloadSignupTabFlow(page);
        }
        await expect(page.getByText(EMAIL_OTP_TEXT.signUpNote, { exact: true })).toBeHidden();
        await setSwitchFlow(emailOtpSignUpSwitch(page), true);
        await expect(page.getByText(EMAIL_OTP_TEXT.signUpNote, { exact: true })).toBeVisible();
        await expect(page.getByRole("button", { name: MANAGE_ROLES })).toBeVisible();

        const body = await saveSignupTabFlow(page);
        expect(body.isEmailOtpSignUpEnabled).toBe(true);
        expect(body).not.toHaveProperty("allowEmailOtp");

        await reloadSignupTabFlow(page);
        await expect(emailOtpSignUpSwitch(page)).toBeChecked();
        await expect(page.getByText(EMAIL_OTP_TEXT.signUpNote, { exact: true })).toBeVisible();
      });

      await test.step("4. Roles stay with email code sign-up alone; Reset restores (H7, H9)", async () => {
        // On screen only: "Sign Up Enabled" is never saved off here.
        await setSwitchFlow(signUpEnabledSwitch(page), false);
        await expect(page.getByRole("button", { name: MANAGE_ROLES })).toBeVisible();
        await setSwitchFlow(emailOtpSignUpSwitch(page), false);
        await expect(page.getByRole("button", { name: MANAGE_ROLES })).toBeHidden();
        await expect(page.getByText(EMAIL_OTP_TEXT.signUpNote, { exact: true })).toBeHidden();

        const reset = page.getByRole("button", { name: "Reset" });
        await expect(reset).toBeEnabled();
        await reset.click();
        await expect(emailOtpSignUpSwitch(page)).toBeChecked();
        await expect(reset).toBeDisabled();
      });

      await test.step("5. Turn on Email code, save the card and reload (H5, H6, C7)", async () => {
        await reloadSignupTabFlow(page);
        if (recorded?.signIn) {
          await setSwitchFlow(emailOtpSignInSwitch(page), false);
          await saveSignInMethodsFlow(page);
          await reloadSignupTabFlow(page);
        }
        await setSwitchFlow(emailOtpSignInSwitch(page), true);
        const body = await saveSignInMethodsFlow(page);
        expect(body.allowEmailOtp).toBe(true);
        expect(Object.keys(body).sort()).toEqual(
          ["allowEmailOtp", "allowEmbedded", "allowOidc", "allowPassword", "allowSocial"].sort(),
        );
        expect(body).not.toHaveProperty("isEmailOtpSignUpEnabled");

        await reloadSignupTabFlow(page);
        await expect(emailOtpSignInSwitch(page)).toBeChecked();
        await expect(emailOtpSignUpSwitch(page)).toBeChecked();
      });

      await test.step("6. Warnings without saving (C4, C3), then reload", async () => {
        await setSwitchFlow(signInMethodSwitch(page, "Embedded login"), false);
        const warning = page.getByText(EMAIL_OTP_TEXT.needsEmbedded, { exact: true });
        await expect(warning).toBeVisible();
        await expect(warning).toHaveAttribute("role", "alert");
        // C4: only a warning; Save stays enabled as long as OIDC login is on.
        if (await signInMethodSwitch(page, "OIDC login").isChecked()) {
          await expect(signInMethodsSaveButton(page)).toBeEnabled();
        }

        await setSwitchFlow(signInMethodSwitch(page, "Password"), false);
        await setSwitchFlow(signInMethodSwitch(page, "Social"), false);
        await expect(page.getByText(EMAIL_OTP_TEXT.locked, { exact: true })).toBeVisible();
        await expect(signInMethodsSaveButton(page)).toBeDisabled();

        await reloadSignupTabFlow(page);
        await expect(signInMethodSwitch(page, "Embedded login")).toBeVisible();
      });

      await test.step("7. A refused save keeps the choice (C5)", async () => {
        const unroute = await refuseLoginPolicySaveFlow(page);
        try {
          await setSwitchFlow(emailOtpSignInSwitch(page), false);
          await signInMethodsSaveButton(page).click();
          await expect(page.getByText(EMAIL_OTP_TEXT.failed, { exact: true }).first()).toBeVisible({
            timeout: ACTION_TIMEOUT,
          });
          await expect(page.getByText(EMAIL_OTP_TEXT.signInSaved, { exact: true })).toBeHidden();
          await expect(emailOtpSignInSwitch(page)).not.toBeChecked();
        } finally {
          await unroute();
        }
        await reloadSignupTabFlow(page);
        await expect(emailOtpSignInSwitch(page)).toBeChecked();
      });

      await test.step("8. Reads without the new fields show both off (C1)", async () => {
        const unroute = await stripEmailOtpFieldsFromReadsFlow(page);
        try {
          await reloadSignupTabFlow(page);
          await expect(emailOtpSignUpSwitch(page)).not.toBeChecked();
          await expect(emailOtpSignInSwitch(page)).not.toBeChecked();
        } finally {
          await unroute();
        }
      });
    } finally {
      if (recorded) await restoreEmailOtpStateFlow(page, recorded);
    }
  });

  test("Signup tab loads with one read of each setting (C12, spec §5)", async ({ page }) => {
    await openSignupTabFlow(page);
    // Count only finished requests: a reload cancels the previous page's requests.
    const finished: Request[] = [];
    const onFinished = (request: Request) => {
      if (isSignupSettingsRead(request) || isLoginPolicyRead(request)) finished.push(request);
    };
    page.on("requestfinished", onFinished);
    try {
      await reloadSignupTabFlow(page);
      await expect
        .poll(() => finished.filter(isLoginPolicyRead).length, { timeout: ACTION_TIMEOUT })
        .toBe(1);
      expect(finished.filter(isSignupSettingsRead)).toHaveLength(1);
    } finally {
      page.off("requestfinished", onFinished);
    }
  });

  test("Signup tab at 375×800: full text, no sideways scroll, Space toggles (H10, H11)", async ({
    page,
  }) => {
    await openSignupTabFlow(page);
    await page.setViewportSize(MOBILE);
    await reloadSignupTabFlow(page);

    await test.step("Places and text at 375 px (H1, H2, H10)", async () => {
      await expectPlacesAndText(page);
      await expectNoHorizontalScrollFlow(page, [
        EMAIL_OTP_TEXT.signUpLabel,
        EMAIL_OTP_TEXT.signUpDescription,
        EMAIL_OTP_TEXT.signInLabel,
        EMAIL_OTP_TEXT.signInHint,
      ]);
    });

    await test.step("Space toggles each switch (H11); nothing is saved", async () => {
      for (const toggle of [emailOtpSignUpSwitch(page), emailOtpSignInSwitch(page)]) {
        const before = await toggle.isChecked();
        await toggle.focus();
        await page.keyboard.press("Space");
        await expect(toggle).toBeChecked({ checked: !before });
      }
      await reloadSignupTabFlow(page);
    });
  });

  test("Signup tab screenshots: both off, both on, Email code without Embedded login (§4)", async ({
    page,
  }) => {
    test.setTimeout(300_000);
    const states = [
      { name: "both-off", signUp: false, signIn: false, embedded: true },
      { name: "both-on", signUp: true, signIn: true, embedded: true },
      { name: "email-code-without-embedded", signUp: false, signIn: true, embedded: false },
    ] as const;

    await openSignupTabFlow(page);
    for (const viewport of [DESKTOP, MOBILE]) {
      await page.setViewportSize(viewport);
      for (const theme of SCREENSHOT_THEMES) {
        for (const state of states) {
          // Set on screen only; the reload drops it again.
          await reloadSignupTabFlow(page);
          await applyTheme(page, theme);
          await setSwitchFlow(emailOtpSignUpSwitch(page), state.signUp);
          await setSwitchFlow(emailOtpSignInSwitch(page), state.signIn);
          await setSwitchFlow(signInMethodSwitch(page, "Embedded login"), state.embedded);
          await expect(page.getByText(EMAIL_OTP_TEXT.needsEmbedded, { exact: true })).toBeVisible({
            visible: !state.embedded,
          });
          await attachScreenshot(
            page,
            test.info(),
            `643-${state.name}-${viewport.width}x${viewport.height}-${theme}`,
          );
        }
      }
    }
    await reloadSignupTabFlow(page);
  });
});
