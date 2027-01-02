import { test } from "../../../support/test-base";
import {
  deleteRecaptchaV3IfPresentFlow,
  editRecaptchaV3ThresholdFlow,
  expectArchiveNamesRecaptchaV3Flow,
  expectRecaptchaV3NotSetUpFlow,
  expectRecaptchaV3SavedFlow,
  expectThresholdDefaultAndErrorFlow,
  navigateToRecaptchaV3Flow,
  openRecaptchaV3SetUpFlow,
  openSwitchOnAndCancelFlow,
  saveRecaptchaV3SetUpFlow,
} from "../../pages/secrets-and-configs/recaptcha-v3";

// Spec blocks-os#653 §10 (story #590, phase 3 of 5). Runs on dev after the merge. It never switches v3 on:
// other tests of the same project use captcha.
const SITE_KEY = "e2e-recaptcha-v3-site-590";
const SECRET = "e2e-recaptcha-v3-secret-590";

test.describe("flows", () => {
  test("reCAPTCHA v3: set up, edit the threshold, see the switch text and the Archive warning, delete", async ({
    page,
  }) => {
    test.setTimeout(300_000);

    try {
      await test.step("Open Secrets & Configs > Captcha and delete v3 settings left by an earlier run", async () => {
        await navigateToRecaptchaV3Flow(page);
        await deleteRecaptchaV3IfPresentFlow(page);
      });

      await test.step("The section shows the note and 'Set up reCAPTCHA v3' (H1, H14)", async () => {
        await expectRecaptchaV3NotSetUpFlow(page);
      });

      await test.step("The set-up dialog offers 0.5 with its help text and refuses 1.1 (H2, C1)", async () => {
        await openRecaptchaV3SetUpFlow(page);
        await expectThresholdDefaultAndErrorFlow(page);
      });

      await test.step("Save with test values: Off, masked site key, configured secret (H1)", async () => {
        await saveRecaptchaV3SetUpFlow(page, SITE_KEY, SECRET, "0.5");
        await expectRecaptchaV3SavedFlow(page, SITE_KEY, "0.5");
      });

      await test.step("Edit with the secret field empty, threshold 0.7; after a reload 0.7 and a configured secret (H4)", async () => {
        await editRecaptchaV3ThresholdFlow(page, "0.7");
        await page.reload({ waitUntil: "domcontentloaded" });
        await navigateToRecaptchaV3Flow(page);
        await expectRecaptchaV3SavedFlow(page, SITE_KEY, "0.7");
      });

      await test.step("The switch-on dialog says which APIs are affected; cancel keeps Off (H9)", async () => {
        await openSwitchOnAndCancelFlow(page);
      });

      await test.step("Archive of the active secret captcha-v3 names 'Google reCAPTCHA v3'; cancel (H10)", async () => {
        await expectArchiveNamesRecaptchaV3Flow(page);
      });

      await test.step("Delete the v3 settings; after a reload the section is not set up (H14)", async () => {
        await navigateToRecaptchaV3Flow(page);
        await deleteRecaptchaV3IfPresentFlow(page);
        await page.reload({ waitUntil: "domcontentloaded" });
        await navigateToRecaptchaV3Flow(page);
        await expectRecaptchaV3NotSetUpFlow(page);
      });
    } finally {
      // Always, also after a failure: no v3 settings stay behind.
      await navigateToRecaptchaV3Flow(page)
        .then(() => deleteRecaptchaV3IfPresentFlow(page))
        .catch(() => undefined);
    }
  });
});
