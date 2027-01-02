import type { Page } from "@playwright/test";
import { test, expect } from "../../../support/test-base";
import {
  EMAIL_OTP_TEXT,
  EMAIL_OTP_TIMEOUT,
  SIGN_IN_METHODS_TEXT,
  cardSwitch,
  leaveAndReturnFlow,
  openSignupTabFlow,
  readSignInMethodsFlow,
  recordSwitchValuesFlow,
  signInMethodsCard,
  signInMethodsSaveButton,
  stubLoginPolicyFlow,
  switchSettingsTabFlow,
  type LoginPolicy,
  type LoginPolicyStub,
} from "../../pages/identity-and-access/settings";

/**
 * os#660 (story #646, spec §10 T5) — the Sign-in methods card shows what is saved and saves only
 * what the admin changed (#650).
 *
 * Runs on dev after the merge with the suite's owner account on the project `test`. Every read and
 * save of `iam/login-policy` is answered in the browser from a policy kept in the test, which also
 * plays "another admin". No save reaches IAM: the test fails if one does. Nothing is stored.
 */

const ACTION_TIMEOUT = EMAIL_OTP_TIMEOUT;
const DESKTOP = { width: 1280, height: 800 };
/** Longer than the 60 seconds for which the console keeps an answer. */
const STALE_AFTER_MS = 61_000;
const EMAIL_CODE = EMAIL_OTP_TEXT.signInLabel;

const START: LoginPolicy = {
  allowEmbedded: true,
  allowOidc: true,
  allowPassword: true,
  allowSocial: true,
  allowEmailOtp: false,
};

/**
 * Opens the Signup tab afresh with `policy` stored, then counts reads and saves from zero. (Opening
 * can load the page twice when the suite's session is renewed, so the opening reads are not counted.)
 */
async function openCard(page: Page, stub: LoginPolicyStub, policy: LoginPolicy = START) {
  stub.reset(policy);
  await openSignupTabFlow(page);
  await expect(signInMethodsCard(page)).toBeVisible({ timeout: ACTION_TIMEOUT });
  await expect.poll(() => stub.reads, { timeout: ACTION_TIMEOUT }).toBeGreaterThanOrEqual(1);
  expect(await readSignInMethodsFlow(page)).toEqual(policy);
  stub.reset(policy);
}

async function setCardSwitch(page: Page, name: string, on: boolean) {
  const node = cardSwitch(page, name);
  await node.click();
  await expect(node).toHaveAttribute("aria-checked", String(on));
}

const message = (page: Page, text: string) => page.getByText(text, { exact: true }).first();

test.describe("Sign-in methods card (#650)", () => {
  test.use({ viewport: DESKTOP, actionTimeout: ACTION_TIMEOUT });

  test("T5: shows what is saved and saves only what changed (H8 to H10, H13, H14, C8, C9, C11)", async ({
    page,
  }) => {
    test.setTimeout(600_000);
    const stub = await stubLoginPolicyFlow(page, START);
    try {
      await test.step("T5a: back from another tab at once sends no second read (C8)", async () => {
        await openCard(page, stub);
        await switchSettingsTabFlow(page, "Auth");
        await switchSettingsTabFlow(page, "Signup");
        await expect(cardSwitch(page, "Social")).toBeVisible({ timeout: ACTION_TIMEOUT });
        await page.waitForTimeout(1_000);
        expect(stub.reads).toBe(0);
      });

      await test.step("T5b: back after more than 60 seconds shows the new value (H8)", async () => {
        await switchSettingsTabFlow(page, "Auth");
        stub.policy = { ...stub.policy, allowSocial: false };
        await page.waitForTimeout(STALE_AFTER_MS);
        await switchSettingsTabFlow(page, "Signup");
        await expect(cardSwitch(page, "Social")).toHaveAttribute("aria-checked", "false", {
          timeout: ACTION_TIMEOUT,
        });
        expect(stub.reads).toBe(1);
      });

      await test.step("T5c: one read, then one save with both changes; no old value (H10, H13, H14)", async () => {
        await openCard(page, stub);
        await setCardSwitch(page, "Social", false);
        // Another admin turns Email code on; this page has not read it.
        stub.policy = { ...stub.policy, allowEmailOtp: true };
        stub.readDelayMs = 2_000;
        const recording = await recordSwitchValuesFlow(page, "Social");
        const readsBefore = stub.reads;

        await signInMethodsSaveButton(page).click();
        // While the slow read runs, the switches and Save are off and Social stays off.
        await expect(signInMethodsSaveButton(page)).toBeDisabled();
        await expect(cardSwitch(page, "Social")).toBeDisabled();
        await expect(cardSwitch(page, "Social")).toHaveAttribute("aria-checked", "false");
        await expect(message(page, SIGN_IN_METHODS_TEXT.saved)).toBeVisible({
          timeout: ACTION_TIMEOUT,
        });
        await expect(signInMethodsSaveButton(page)).toBeEnabled({ timeout: ACTION_TIMEOUT });
        // Later renders must not bring an old value back either.
        await page.waitForTimeout(3_000);
        const seen = await recording.stop();

        expect(stub.reads - readsBefore, "one read after the click").toBe(1);
        expect(stub.saves).toEqual([{ ...START, allowSocial: false, allowEmailOtp: true }]);
        expect(stub.order.slice(-2)).toEqual(["read", "save"]);
        expect(
          seen.every((value) => value === "false"),
          `Social showed ${seen.join(",")}`,
        ).toBe(true);
        expect(await readSignInMethodsFlow(page)).toEqual({
          ...START,
          allowSocial: false,
          allowEmailOtp: true,
        });
      });

      await test.step("T5d: new values after 60 seconds keep the unsaved change (H9)", async () => {
        await openCard(page, stub);
        await setCardSwitch(page, EMAIL_CODE, true);
        stub.policy = { ...START, allowOidc: false, allowSocial: false };
        await page.waitForTimeout(STALE_AFTER_MS);
        await leaveAndReturnFlow(page);
        await expect.poll(() => stub.reads, { timeout: ACTION_TIMEOUT }).toBe(1);
        await expect(cardSwitch(page, "Social")).toHaveAttribute("aria-checked", "false", {
          timeout: ACTION_TIMEOUT,
        });
        expect(await readSignInMethodsFlow(page)).toEqual({
          ...START,
          allowOidc: false,
          allowSocial: false,
          allowEmailOtp: true,
        });
        expect(stub.saves).toEqual([]);
      });

      await test.step("T5e: the read on Save fails: no save, the message, the change stays (C9)", async () => {
        await openCard(page, stub);
        await setCardSwitch(page, "Social", false);
        stub.failReads = true;
        await signInMethodsSaveButton(page).click();
        await expect(message(page, SIGN_IN_METHODS_TEXT.notLoaded)).toBeVisible({
          timeout: ACTION_TIMEOUT,
        });
        expect(stub.saves).toEqual([]);
        await expect(cardSwitch(page, "Social")).toHaveAttribute("aria-checked", "false");
      });

      await test.step("T5e: the same while the browser is offline (C9)", async () => {
        await openCard(page, stub);
        await setCardSwitch(page, "Social", false);
        await page.context().setOffline(true);
        try {
          await signInMethodsSaveButton(page).click();
          await expect(message(page, SIGN_IN_METHODS_TEXT.notLoaded)).toBeVisible({
            timeout: ACTION_TIMEOUT,
          });
        } finally {
          await page.context().setOffline(false);
        }
        expect(stub.saves).toEqual([]);
        await expect(cardSwitch(page, "Social")).toHaveAttribute("aria-checked", "false");
      });

      await test.step("T5f: the latest values and the change would lock everyone out (C11)", async () => {
        await openCard(page, stub);
        // Another admin turned Password off; this page still shows it on.
        stub.policy = { ...START, allowPassword: false };
        await setCardSwitch(page, "Social", false);
        await expect(signInMethodsSaveButton(page)).toBeEnabled();
        await signInMethodsSaveButton(page).click();
        await expect(message(page, SIGN_IN_METHODS_TEXT.locked)).toBeVisible({
          timeout: ACTION_TIMEOUT,
        });
        await expect(cardSwitch(page, "Password")).toHaveAttribute("aria-checked", "false");
        await expect(cardSwitch(page, "Social")).toHaveAttribute("aria-checked", "false");
        await expect(signInMethodsSaveButton(page)).toBeDisabled();
        await expect(page.getByText(SIGN_IN_METHODS_TEXT.notLoaded)).toHaveCount(0);
        expect(stub.saves).toEqual([]);
      });

      expect(stub.leakedSaves, "no save reached IAM").toEqual([]);
    } finally {
      await stub.remove().catch(() => undefined);
      await page.unrouteAll({ behavior: "ignoreErrors" });
    }
  });
});
