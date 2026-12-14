import { e2eCredentials } from "../../../support/env";
import { expect, test } from "../../../support/test-base";
import { openTemplateDetails } from "../../pages/email-management/copy-to-organizations";
import {
  SAFE_CODE,
  attachScreenshots,
  configurationIdNamed,
  createTemplateOnConfiguration,
  failedOutgoingRow,
  failureFixtureNames,
  mailIdOf,
  mailboxMail,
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
 *
 * #378 (story #373 Phase 2) §10 steps 2-5: the failed attempt is a metadata-only `Failed` row in
 * the mailbox, found by the mail id from `errors.Send`, and listed under Status → Failed with its
 * failure code on the details page. SES grouping and precedence need SNS on dev (§12 covers them).
 */

const CONFIG_PASSWORD = "SuperSecret123";
const CONFIG_HOST = "smtp.example.com";

test.describe("Mail send failure code (#373)", () => {
  test("a failed test mail answers with a safe code, shown once in the toast", async ({
    page,
  }, testInfo) => {
    test.setTimeout(300_000);
    const names = failureFixtureNames();
    let templateId: string | undefined;
    let configId: string | undefined;
    let configSaved = false;
    let attempt: { mailId: string; code: string } | undefined;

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
        configId = await configurationIdNamed(page, api, names.config);
        expect(configId, `${names.config} was saved`).toBeTruthy();
        templateId = await createTemplateOnConfiguration(
          page,
          api,
          names.template,
          configId as string,
          names.subject,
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

        // #378 §10 step 2
        attempt = { mailId: mailIdOf(send), code };
      });

      await test.step("#378 2-4: the attempt is a Failed mailbox row found by the mail id", async () => {
        if (!attempt) throw new Error("Step 3-6 did not report a failed send");
        const byMessageId = await mailboxMail(page, api, "MessageId", attempt.mailId);
        expect(byMessageId.status, "GetMailBoxMail?MessageId=<mail id>").toBe(200);
        const mail = byMessageId.mail;
        // H1, H2, H5, H10
        expect(mail?.status).toBe("Failed");
        expect(mail?.failureCode).toBe(attempt.code);
        expect(mail?.mailId).toBe(attempt.mailId);
        expect(mail?.isTestMail).toBe(true);
        expect(mail?.mailServerConfigurationId).toBe(configId);
        expect(mail?.purpose).toBe(names.template);
        // C3: metadata only
        expect(mail?.body ?? "").toBe("");
        expect(mail?.rawMime ?? null).toBeNull();

        // H10
        const byItemId = await mailboxMail(page, api, "ItemId", attempt.mailId);
        expect(byItemId.status, "GetMailBoxMail?ItemId=<mail id>").toBe(200);
        expect(byItemId.mail?.itemId).toBe(mail?.itemId);
        expect(byItemId.mail?.status).toBe("Failed");
        expect(byItemId.mail?.failureCode).toBe(attempt.code);
      });

      await test.step("#378 5: Outgoing Mails lists it under Failed with its failure code", async () => {
        if (!attempt) throw new Error("Step 3-6 did not report a failed send");
        // H13, H14
        const row = await failedOutgoingRow(page, names.subject);
        await expect(row.getByText("Failed", { exact: true })).toBeVisible();
        await attachScreenshots(page, testInfo, "outgoing-failed");

        // H15
        await row.click();
        await expect(page.getByRole("heading", { name: names.subject, exact: true })).toBeVisible({
          timeout: 30_000,
        });
        const codeLine = page.getByText("Failure code", { exact: true });
        await expect(codeLine).toBeVisible({ timeout: 15_000 });
        await expect(codeLine.locator("..")).toContainText(`Failure code ${attempt.code}`);
        await attachScreenshots(page, testInfo, "details-failed");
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
