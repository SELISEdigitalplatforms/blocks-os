import { expect } from "@playwright/test";
import { test } from "../../../support/test-base";
import {
  addSecondCaptchaProviderFlow,
  clearLeftoverCaptchaConfigsFlow,
  navigateToCaptchaFlow,
} from "../../pages/secrets-and-configs/captcha";
import {
  API_VERIFICATION_TEST_API,
  apiCatalogIsEmpty,
  apiRow,
  enableOnlyCaptchaConfigFlow,
  navigateToApiVerificationFlow,
  openApiVerificationFromMenuFlow,
  pickServiceFlow,
  removeRuleFlow,
  ruleSwitch,
  searchApisFlow,
  setRuleSwitchFlow,
} from "../../pages/secrets-and-configs/api-verification";

const API = API_VERIFICATION_TEST_API;

// Spec #633 §10 (story #617). Needs rollout steps 1-5 on dev: the feature, its permissions and the catalog.
test.describe("flows", () => {
  test("API Verification: protect an API with captcha, change an option, switch it off", async ({
    page,
  }) => {
    test.setTimeout(300_000);
    let captchaCreated = false;

    try {
      await test.step("Remove a rule left by an earlier run, then create a captcha configuration", async () => {
        await navigateToApiVerificationFlow(page);
        test.skip(await apiCatalogIsEmpty(page), "API catalog not added on dev");
        await removeRuleFlow(page, API);
        await navigateToCaptchaFlow(page);
        await clearLeftoverCaptchaConfigsFlow(page);
        await addSecondCaptchaProviderFlow(
          page,
          "Google reCAPTCHA",
          "api-verification-site",
          "api-verification-secret",
        );
        captchaCreated = true;
        await enableOnlyCaptchaConfigFlow(page);
      });

      await test.step("Open API Verification from the menu: the API is there, captcha off, no options (H1, H10, H17)", async () => {
        await openApiVerificationFromMenuFlow(page);
        await expect(apiRow(page, API)).toBeVisible({ timeout: 30_000 });
        await expect(apiRow(page, API).getByText("blocks-os", { exact: true })).toBeVisible();
        await expect(ruleSwitch(page, API, "Captcha")).toHaveAttribute("aria-checked", "false");
        await expect(ruleSwitch(page, API, "Calls without a user")).toHaveCount(0);
        await expect(ruleSwitch(page, API, "Background work")).toHaveCount(0);
      });

      await test.step("Search without a match, clear the filters, then show only blocks-os (H9, H16)", async () => {
        await searchApisFlow(page, "no-api-has-this-name-633");
        await expect(page.getByText("No results", { exact: true })).toBeVisible({
          timeout: 30_000,
        });
        await page.getByRole("button", { name: "Clear filters" }).click();
        await expect(apiRow(page, API)).toBeVisible({ timeout: 30_000 });
        await pickServiceFlow(page, "blocks-os");
        await expect(apiRow(page, API)).toBeVisible();
        const services = page.getByRole("table").getByText(/^blocks-/);
        await expect(services.first()).toBeVisible();
        for (const service of await services.allTextContents()) {
          expect(service).toBe("blocks-os");
        }
      });

      await test.step("Switch captcha on: both options appear, off (H3); Background work stays on after a reload (H4)", async () => {
        await setRuleSwitchFlow(page, API, "Captcha", true);
        await expect(ruleSwitch(page, API, "Calls without a user")).toHaveAttribute(
          "aria-checked",
          "false",
          {
            timeout: 30_000,
          },
        );
        await expect(ruleSwitch(page, API, "Background work")).toHaveAttribute(
          "aria-checked",
          "false",
        );
        await setRuleSwitchFlow(page, API, "Background work", true);
        await page.reload();
        await expect(ruleSwitch(page, API, "Background work")).toHaveAttribute(
          "aria-checked",
          "true",
          {
            timeout: 30_000,
          },
        );
        await expect(ruleSwitch(page, API, "Captcha")).toHaveAttribute("aria-checked", "true");
      });

      await test.step("Disabling the only captcha configuration is refused with a count (H11)", async () => {
        await navigateToCaptchaFlow(page);
        const disable = page.getByRole("button", { name: "Disable" });
        await expect(disable).toHaveCount(1, { timeout: 30_000 });
        await disable.click();
        await expect(page.getByRole("heading", { name: "Disable CAPTCHA?" })).toBeVisible();
        await page.getByRole("button", { name: "Yes" }).click();
        await expect(
          page.getByText(
            /^\d+ APIs? needs? a captcha\. Switch it off for (them|it) on the API Verification page first\.$/,
          ),
        ).toBeVisible({ timeout: 30_000 });
        await page.keyboard.press("Escape");
        await page.reload();
        await expect(page.getByRole("button", { name: "Disable" })).toHaveCount(1, {
          timeout: 30_000,
        });
      });

      await test.step("Switch captcha off: it stays off after a reload (H5)", async () => {
        await navigateToApiVerificationFlow(page);
        await setRuleSwitchFlow(page, API, "Captcha", false);
        await page.reload();
        await expect(ruleSwitch(page, API, "Captcha")).toHaveAttribute("aria-checked", "false", {
          timeout: 30_000,
        });
        await expect(ruleSwitch(page, API, "Background work")).toHaveCount(0);
      });
    } finally {
      // Always: the rule first, then the captcha configuration, so the suite's captcha flow is not affected.
      await navigateToApiVerificationFlow(page).catch(() => undefined);
      if (!(await apiCatalogIsEmpty(page).catch(() => true))) {
        await removeRuleFlow(page, API).catch(() => undefined);
      }
      if (captchaCreated) {
        await navigateToCaptchaFlow(page).catch(() => undefined);
        await clearLeftoverCaptchaConfigsFlow(page).catch(() => undefined);
      }
    }
  });
});
