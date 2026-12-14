import { e2eCredentials } from "../../../support/env";
import { expect, test } from "../../../support/test-base";
import { openTemplateDetails } from "../../pages/email-management/copy-to-organizations";
import {
  SAFE_CODE,
  configurationIdNamed,
  createTemplateOnConfiguration,
  failureFixtureNames,
  occurrences,
  isSendSentence,
  sendTestMailFromDetails,
  toastShowing,
} from "../../pages/email-management/mail-failure-code";
import { deleteTemplate } from "../../pages/email-management/mail-template-subject";
import { openEmailPageWithApi } from "../../pages/secrets-and-configs/assign-templates";
import {
  configMenuButton,
  deleteEmailConfigFlow,
  fillAndSaveEmailConfigFlow,
  navigateToEmailFlow,
  openAddEmailConfigDialogFlow,
} from "../../pages/secrets-and-configs/email";

/**
 * #377 (story #373) §10: a test mail through an SMTP configuration that cannot deliver
 * (smtp.example.com) answers HTTP 400 with a safe failure code in `Send` and `Code`, leaks no
 * host, password or address, and the toast shows the code once. Office 365, the SMTP replies,
 * the vault states, the queued path and the status event are covered by the unit tests (§12).
 */

const CONFIG_PASSWORD = "SuperSecret123";
const CONFIG_HOST = "smtp.example.com";

test.describe("Mail send failure code (#373)", () => {
  test("a failed test mail answers with a safe code, shown once in the toast", async ({ page }) => {
    test.setTimeout(240_000);
    const names = failureFixtureNames();
    let templateId: string | undefined;
    let configSaved = false;

    const api = await openEmailPageWithApi(page);
    try {
      await test.step("1: an outbound SMTP configuration that cannot deliver", async () => {
        await openAddEmailConfigDialogFlow(page);
        await fillAndSaveEmailConfigFlow(page, names.config);
        // Set before the list shows it, so cleanup deletes a saved configuration even if this step fails.
        configSaved = true;
        await expect(configMenuButton(page, names.config)).toBeVisible({ timeout: 15_000 });
      });

      await test.step("2: a template on that configuration", async () => {
        const configId = await configurationIdNamed(page, api, names.config);
        expect(configId, `${names.config} was saved`).toBeTruthy();
        templateId = await createTemplateOnConfiguration(
          page,
          api,
          names.template,
          configId as string,
        );
      });

      await test.step("3-6: Send test Email answers 400 with a safe code, shown once", async () => {
        await openTemplateDetails(page, names.template);
        const failure = await sendTestMailFromDetails(page);

        // H1, C11
        expect(failure.status, failure.raw).toBe(400);
        const code = failure.errors.Code ?? "";
        expect(code, "errors.Code").toMatch(SAFE_CODE);
        const send = failure.errors.Send ?? "";
        expect(isSendSentence(send, code), `errors.Send is the code's sentence: ${send}`).toBe(
          true,
        );

        // C3
        expect(failure.raw).not.toContain(CONFIG_HOST);
        expect(failure.raw).not.toContain(CONFIG_PASSWORD);
        expect(failure.raw.toLowerCase()).not.toContain(e2eCredentials().email.toLowerCase());

        // H12
        const toast = toastShowing(page, send);
        await expect(toast).toBeVisible({ timeout: 15_000 });
        expect(occurrences(await toast.innerText(), code), "the code in the toast").toBe(1);
      });
    } finally {
      await test.step("7: cleanup", async () => {
        if (templateId) await deleteTemplate(page, api, templateId);
        if (configSaved) {
          await navigateToEmailFlow(page);
          await deleteEmailConfigFlow(page, names.config);
        }
      });
    }
  });
});
