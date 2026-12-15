import { expect, test } from "../../../support/test-base";
import {
  navigateToSettingsFlow,
  switchSettingsTabFlow,
  lockoutValidationFlow,
  resetDiscardsEditFlow,
  saveValidAuthSettingFlow,
  certificateActionsPresentFlow,
  toggleOidcHidesPathsFlow,
  toggleLogoutAndEditRegexFlow,
  enableSignupAndAssignRolesFlow,
  cancelMultiOrgConfirmationFlow,
  confirmMultiOrgFlow,
  mobileTabsSwitchFlow,
  signupAutoJoinFlow,
  disabledOrgSignInToggleFlow,
  consoleWithoutDisabledOrgMessageFlow,
  emailDomainSsoSection,
  emailFirstSwitch,
  nextAuthConfigSave,
  oidcSwitch,
  readAuthConfigOnLoadFlow,
  restoreIamSettingsFlow,
  saveIamTabFlow,
  setAccountActionBaseUrlFlow,
  setSwitchFlow,
  type IamSettingsTarget,
} from "../../pages/identity-and-access/settings";

// Settings flow: the default Auth tab, strict numeric validation, a valid
// save, then a walk across the IAM / Signup / Organization tabs.
test.describe("flows", () => {
  test("Settings flow: Auth tab strict validation -> save -> IAM/Signup/Organization tabs", async ({
    page,
  }) => {
    test.setTimeout(180_000);

    await test.step("Navigate to Settings (renders as Auth Configuration)", async () => {
      await navigateToSettingsFlow(page);
    });

    await test.step("Strict validation: a non-positive value is rejected", async () => {
      await lockoutValidationFlow(page);
    });

    await test.step("Reset discards an edited Token Configuration field", async () => {
      await resetDiscardsEditFlow(page);
    });

    await test.step("A valid value enables Save, and saving shows a success toast", async () => {
      await saveValidAuthSettingFlow(page);
    });

    await test.step("Certificate 'Copy' and 'Download' actions are present in Infrastructure", async () => {
      await certificateActionsPresentFlow(page);
    });

    await test.step("Navigate to the IAM tab", async () => {
      await switchSettingsTabFlow(page, "IAM");
    });

    await test.step("OIDC toggle hides the Activation & Recovery Paths fields, then Reset restores them", async () => {
      await toggleOidcHidesPathsFlow(page);
    });

    await test.step("Toggle 'Logout on Password Change', edit the strength regex, and save", async () => {
      await toggleLogoutAndEditRegexFlow(page);
    });

    await test.step("Navigate to the Signup tab", async () => {
      await switchSettingsTabFlow(page, "Signup");
    });

    await test.step("Enable Sign Up, assign a default role and permission, then save", async () => {
      await enableSignupAndAssignRolesFlow(page);
    });

    await test.step("Navigate to the Organization tab", async () => {
      await switchSettingsTabFlow(page, "Organization");
    });

    await test.step("Cancelling the enable-multi-org confirmation leaves it off", async () => {
      await cancelMultiOrgConfirmationFlow(page);
    });

    await test.step("Disabled-organization sign-in toggle (#749 H1, C1; H3, H4 when multi-org is on)", async () => {
      await disabledOrgSignInToggleFlow(page);
    });

    await test.step("Confirming enables multi-org and reveals the Creation Workflows card", async () => {
      await confirmMultiOrgFlow(page);
    });

    await test.step("Auto-join card: picker, Default warning and save payload (#658)", async () => {
      await signupAutoJoinFlow(page);
    });

    await test.step("Switch tabs via the mobile Select dropdown", async () => {
      await mobileTabsSwitchFlow(page);
    });

    await test.step("Console renders after login without the disabled-organization message (#749 H9, C6)", async () => {
      await consoleWithoutDisabledOrgMessageFlow(page);
    });
  });

  // #414 §10 Part B (story #409 rule 9): the email-first switch on the IAM tab.
  test("Settings email-first switch: shown with OIDC on, saved, kept by other tabs (#414)", async ({
    page,
  }, testInfo) => {
    test.setTimeout(240_000);
    let original: IamSettingsTarget | undefined;

    try {
      await test.step("Read the stored IAM settings as the page loads them", async () => {
        await navigateToSettingsFlow(page);
        original = await readAuthConfigOnLoadFlow(page);
      });

      await test.step("1. With OIDC off the Email-domain SSO routing section is hidden (C9)", async () => {
        await switchSettingsTabFlow(page, "IAM");
        await setSwitchFlow(oidcSwitch(page), false);
        await expect(emailDomainSsoSection(page)).toBeHidden();
      });

      await test.step("2. OIDC on shows the section with the stored switch value (H7)", async () => {
        await setSwitchFlow(oidcSwitch(page), true);
        await expect(emailDomainSsoSection(page)).toBeVisible();
        await expect(emailFirstSwitch(page)).toHaveAttribute(
          "aria-checked",
          String(original!.emailFirstSignIn),
        );
      });

      await test.step("3. Switch on and save; a reload shows it on (H8)", async () => {
        await setSwitchFlow(emailFirstSwitch(page), true);
        const body = await saveIamTabFlow(page);
        expect(body.isOidcEnabled).toBe(true);
        expect(body.emailFirstSignIn).toBe(true);
        await page.reload({ waitUntil: "domcontentloaded" });
        await switchSettingsTabFlow(page, "IAM");
        await expect(emailFirstSwitch(page)).toHaveAttribute("aria-checked", "true", {
          timeout: 15_000,
        });
      });

      await test.step("4. Screenshot (b)", async () => {
        const path = testInfo.outputPath("b-iam-email-first.png");
        await page.screenshot({ path, fullPage: true, animations: "disabled" });
        await testInfo.attach("b-iam-email-first", { path, contentType: "image/png" });
      });

      await test.step("5. Saving the Auth tab keeps the switch (H9)", async () => {
        await switchSettingsTabFlow(page, "Auth");
        const accessToken = page.getByRole("spinbutton").first();
        await expect(accessToken).toBeVisible({ timeout: 10_000 });
        const before = await accessToken.inputValue();
        await accessToken.fill(String(Number(before) + 1));
        const save = page.getByRole("button", { name: "Save", exact: true });
        const sent = nextAuthConfigSave(page);
        await save.click();
        expect((await sent).emailFirstSignIn).toBe(true);
        await expect(
          page.getByText("Authentication settings updated successfully", { exact: true }),
        ).toBeVisible({ timeout: 15_000 });
        // The form takes the saved values as its baseline only when the console has read
        // auth/config again; until then typing the old value back leaves it "unchanged" and Save
        // disabled (post-merge E2E of #414, r7). Wait until the form is clean on the saved values.
        await expect(save).toBeDisabled({ timeout: 15_000 });
        await expect(accessToken).toHaveValue(String(Number(before) + 1));

        await accessToken.fill(before);
        await expect(save).toBeEnabled();
        const restored = nextAuthConfigSave(page);
        await save.click();
        expect((await restored).emailFirstSignIn).toBe(true);
      });

      await test.step("6. OIDC off hides the section and keeps the stored switch value (C9)", async () => {
        await switchSettingsTabFlow(page, "IAM");
        await setSwitchFlow(oidcSwitch(page), false);
        await expect(emailDomainSsoSection(page)).toBeHidden();
        await setAccountActionBaseUrlFlow(page, original!);
        const body = await saveIamTabFlow(page);
        expect(body.isOidcEnabled).toBe(false);
        expect(body.emailFirstSignIn).toBe(true);
        expect(body.accountActionBaseUrl).toBe(original!.accountActionBaseUrl);
      });
    } finally {
      if (original) await restoreIamSettingsFlow(page, original);
    }
  });
});
