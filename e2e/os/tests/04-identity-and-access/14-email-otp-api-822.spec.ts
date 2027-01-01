import type { APIRequestContext } from "@playwright/test";
import { test, expect } from "../../../support/test-base";
import { e2eTestEmailDomain } from "../../../support/env";
import {
  LOGIN_OPTIONS,
  OTP_RESEND,
  OTP_START,
  OTP_VERIFY,
  SIGNUP_SETTINGS,
  anonymousCall,
  anyCode,
  consoleIamFlow,
  createSilentUser,
  deactivateUser,
  failOnCaptcha,
  findUserId,
  headerNames,
  headerValue,
  newAnonymousBrowser,
  otpCookie,
  p95,
  readLoginPolicy,
  readSignUpSettings,
  saveLoginPolicyWithoutOtp,
  saveSignUpSettingsWithoutOtp,
  timed,
  type ConsoleIam,
  type LoginPolicy,
  type SignUpSettings,
} from "../../pages/identity-and-access/email-otp-api";
import {
  openSignupTabFlow,
  restoreEmailOtpStateFlow,
  type EmailOtpState,
} from "../../pages/identity-and-access/settings";
import { readProjectKeyFlow } from "../../pages/secrets-and-configs/email-domain-sso";

// blocks-iam#822 — email code (OTP) sign-up and sign-in API, bound to the requesting browser
// (spec §10), on project `test`. Moved here from blocks-iam `e2e/tests/auth/email-otp.spec.ts`
// (decision in blocks-iam#822, issue comment 8275315269): the blocks-iam suite signs in as the
// root tenant, which can neither read the project settings nor use email codes (D10, C11).
//
// Runs right after the #643 settings spec (`13-email-otp-settings.spec.ts`, next entry in
// features.mjs; the suite runs with one worker in that order): both change the same two switches.
// The switches are set through the console's Signup tab (the #643 page helpers) and put back to
// the values read at the start in `finally`.
//
// The runner has no mailbox, so no step uses a real code: the right-code paths are proven by the
// blocks-iam server tests (D14). Each anonymous "browser" is its own request context with its own
// cookie jar and only the project key.
//
// Budget: steps 4-10 make about 40 sends, inside the 50 per IP per hour limit (not raised for the
// test). Do not run this file twice within one hour from the same IP. If project `test` enforces
// captcha, the run fails with a clear message and the captcha settings are left alone.
//
// Cleanup: both switches are restored in `finally`, and the user created in step 4 (only if this
// run created it) is deactivated. OTP itself creates no user here.

const BUDGET_MS = 1000;

const runId = `${Date.now()}`;
const testEmail = (label: string) => `e2e-otp-${runId}-${label}@${e2eTestEmailDomain()}`;

test.describe("Email code sign-up and sign-in API (blocks-iam#822)", () => {
  test.describe.configure({ mode: "serial" });

  test("settings, browser binding, wrong codes, resend, limits and timing", async ({
    page,
    playwright,
  }) => {
    test.setTimeout(300_000);
    let projectKey = "";
    const browsers: APIRequestContext[] = [];
    const browser = async () => {
      const created = await newAnonymousBrowser(playwright, projectKey);
      browsers.push(created);
      return created;
    };
    let api: ConsoleIam | undefined;
    let originalSignUp: SignUpSettings | undefined;
    let originalPolicy: LoginPolicy | undefined;
    let recorded: EmailOtpState | undefined;
    let createdUserId: string | undefined;

    const switches = async (target: EmailOtpState) => {
      await openSignupTabFlow(page);
      await restoreEmailOtpStateFlow(page, target);
    };

    try {
      await test.step("0. Project key, console IAM session and both settings", async () => {
        projectKey = await readProjectKeyFlow(page);
        api = await consoleIamFlow(page);
        originalSignUp = await readSignUpSettings(api);
        originalPolicy = await readLoginPolicy(api);
        expect(typeof originalSignUp.isEmailOtpSignUpEnabled).toBe("boolean");
        expect(typeof originalPolicy.allowEmailOtp).toBe("boolean");
        recorded = {
          signUp: originalSignUp.isEmailOtpSignUpEnabled ?? false,
          signIn: originalPolicy.allowEmailOtp ?? false,
        };
        test.info().annotations.push({
          type: "822-recorded",
          description: `sign-up ${recorded.signUp}, sign-in ${recorded.signIn}`,
        });
      });
      const iam = api as ConsoleIam;
      const signUpStored = originalSignUp as SignUpSettings;
      const policyStored = originalPolicy as LoginPolicy;

      await test.step("[Positive] C16: a save without the new fields keeps both switches", async () => {
        const savedSignUp = await saveSignUpSettingsWithoutOtp(iam, signUpStored);
        expect(savedSignUp.status, savedSignUp.raw).toBe(200);
        const savedPolicy = await saveLoginPolicyWithoutOtp(iam, policyStored);
        expect(savedPolicy.status, savedPolicy.raw).toBe(200);
        expect((await readSignUpSettings(iam)).isEmailOtpSignUpEnabled).toBe(
          signUpStored.isEmailOtpSignUpEnabled,
        );
        expect((await readLoginPolicy(iam)).allowEmailOtp).toBe(policyStored.allowEmailOtp);
      });

      await test.step("[Negative] C11: both switches off, start is refused", async () => {
        await switches({ signUp: false, signIn: false });
        const refused = await anonymousCall(await browser(), iam.iamApi, "POST", OTP_START, {
          email: testEmail("off"),
        });
        expect(refused.status, refused.raw).toBe(403);
        expect(refused.json.error).toBe("login_method_not_allowed");
      });

      await test.step("[Positive] H2, H15: both switches on, read back from every endpoint", async () => {
        expect(policyStored.allowEmbedded, "project test must allow embedded login").toBe(true);
        await switches({ signUp: true, signIn: true });
        expect((await readSignUpSettings(iam)).isEmailOtpSignUpEnabled).toBe(true);
        const policy = await readLoginPolicy(iam);
        expect(policy.allowEmailOtp).toBe(true);
        expect(policy.allowEmbedded).toBe(policyStored.allowEmbedded);
        expect(policy.allowPassword).toBe(policyStored.allowPassword);
        const anonymous = await browser();
        const signUp = await anonymousCall(anonymous, iam.iamApi, "GET", SIGNUP_SETTINGS);
        expect(signUp.status, signUp.raw).toBe(200);
        expect(signUp.json.isEmailOtpSignUpEnabled).toBe(true);
        const options = await anonymousCall(anonymous, iam.iamApi, "GET", LOGIN_OPTIONS);
        expect(options.status, options.raw).toBe(200);
        const signIn = options.json.signIn as { embedded?: { emailOtp?: boolean } };
        expect(signIn.embedded?.emailOtp).toBe(true);
        expect(options.raw).not.toContain("email_otp");
      });

      const unknownEmail = testEmail("unknown");
      const existingEmail = testEmail("existing");
      const first = await browser();
      const second = await browser();
      let unknownChallenge = "";
      let existingChallenge = "";

      await test.step("[Security] C6, H3: unknown and existing emails get the same answer", async () => {
        createdUserId = await createSilentUser(iam, existingEmail);

        const unknown = await anonymousCall(first, iam.iamApi, "POST", OTP_START, {
          email: unknownEmail,
        });
        failOnCaptcha(unknown);
        const existing = await anonymousCall(second, iam.iamApi, "POST", OTP_START, {
          email: existingEmail,
        });
        expect(unknown.status, unknown.raw).toBe(200);
        expect(existing.status, existing.raw).toBe(200);
        expect(Object.keys(existing.json).sort()).toEqual(Object.keys(unknown.json).sort());
        expect(existing.json.expiresInSeconds).toBe(unknown.json.expiresInSeconds);
        expect(existing.json.resendAfterSeconds).toBe(unknown.json.resendAfterSeconds);
        expect(headerNames(existing)).toEqual(headerNames(unknown));
        expect(unknown.json.expiresInSeconds).toBe(300);
        expect(unknown.json.resendAfterSeconds).toBe(60);

        const cookie = otpCookie(unknown, projectKey);
        expect(cookie, "browser cookie").toBeTruthy();
        const flags = (cookie as string).toLowerCase();
        expect(flags.includes("httponly"), "cookie is HttpOnly").toBe(true);
        expect(flags.includes("secure"), "cookie is Secure").toBe(true);
        expect(flags.includes("samesite=lax"), "cookie is SameSite=Lax").toBe(true);
        expect(flags.includes("path=/"), "cookie has Path=/").toBe(true);
        const secret = (cookie as string).split(";")[0].split("=")[1];
        expect(secret.length, "cookie holds a browser secret").toBeGreaterThan(0);
        expect(unknown.raw.includes(secret), "the body holds no browser secret").toBe(false);
        expect(Object.keys(unknown.json).sort()).toEqual([
          "challengeId",
          "expiresInSeconds",
          "isSuccess",
          "resendAfterSeconds",
        ]);
        expect(headerValue(unknown, "cache-control")).toContain("no-store");

        unknownChallenge = String(unknown.json.challengeId);
        existingChallenge = String(existing.json.challengeId);
      });

      await test.step("[Security] C1: the challenge id from another browser is refused", async () => {
        const other = await anonymousCall(second, iam.iamApi, "POST", OTP_VERIFY, {
          challengeId: unknownChallenge,
          code: anyCode(1),
        });
        expect(other.status, other.raw).toBe(403);
        expect(other.json.error).toBe("otp_browser_mismatch");
        const noCookie = await anonymousCall(await browser(), iam.iamApi, "POST", OTP_VERIFY, {
          challengeId: unknownChallenge,
          code: anyCode(2),
        });
        expect(noCookie.status, noCookie.raw).toBe(403);
        expect(noCookie.json.error).toBe("otp_browser_mismatch");
      });

      await test.step("[Negative] C3: four wrong codes, then the fifth spends the challenge", async () => {
        for (let i = 0; i < 4; i++) {
          const wrong = await anonymousCall(first, iam.iamApi, "POST", OTP_VERIFY, {
            challengeId: unknownChallenge,
            code: anyCode(10 + i),
          });
          expect(wrong.status, wrong.raw).toBe(400);
          expect(wrong.json.error).toBe("otp_invalid_code");
        }
        const fifth = await anonymousCall(first, iam.iamApi, "POST", OTP_VERIFY, {
          challengeId: unknownChallenge,
          code: anyCode(20),
        });
        expect(fifth.status, fifth.raw).toBe(400);
        expect(fifth.json.error).toBe("otp_challenge_invalid");
        const after = await anonymousCall(first, iam.iamApi, "POST", OTP_VERIFY, {
          challengeId: unknownChallenge,
          code: anyCode(21),
        });
        expect(after.status, after.raw).toBe(400);
        expect(after.json.error).toBe("otp_challenge_invalid");
      });

      await test.step("[Negative] C9: a resend at once is too soon", async () => {
        const resend = await anonymousCall(second, iam.iamApi, "POST", OTP_RESEND, {
          challengeId: existingChallenge,
        });
        expect(resend.status, resend.raw).toBe(429);
        expect(resend.json.error).toBe("otp_resend_too_soon");
        const retryAfter = Number(headerValue(resend, "retry-after"));
        expect(retryAfter).toBeGreaterThan(0);
        expect(retryAfter).toBeLessThanOrEqual(60);
      });

      await test.step("[Security] C5: no user exists for the unknown email", async () => {
        expect(await findUserId(iam, unknownEmail)).toBeUndefined();
      });

      await test.step("[Performance] C20: 30 starts and 30 wrong-code verifies within 1 s p95", async () => {
        const starts: number[] = [];
        const verifies: number[] = [];
        for (let i = 0; i < 30; i++) {
          const timedBrowser = await browser();
          const [started, startMs] = await timed(() =>
            anonymousCall(timedBrowser, iam.iamApi, "POST", OTP_START, {
              email: testEmail(`timing-${i}`),
            }),
          );
          expect(started.status, started.raw).toBe(200);
          starts.push(startMs);
          const [verified, verifyMs] = await timed(() =>
            anonymousCall(timedBrowser, iam.iamApi, "POST", OTP_VERIFY, {
              challengeId: started.json.challengeId,
              code: anyCode(100 + i),
            }),
          );
          expect(verified.status, verified.raw).toBe(400);
          verifies.push(verifyMs);
        }
        test.info().annotations.push({
          type: "timing",
          description: `start p95 ${p95(starts).toFixed(0)} ms, verify p95 ${p95(verifies).toFixed(0)} ms`,
        });
        expect(p95(starts)).toBeLessThanOrEqual(BUDGET_MS);
        expect(p95(verifies)).toBeLessThanOrEqual(BUDGET_MS);
      });

      await test.step("[Negative] C8: the sixth start for one email is limited", async () => {
        const limitedEmail = testEmail("limit");
        for (let i = 0; i < 5; i++) {
          const allowed = await anonymousCall(await browser(), iam.iamApi, "POST", OTP_START, {
            email: limitedEmail,
          });
          expect(allowed.status, allowed.raw).toBe(200);
        }
        const sixth = await anonymousCall(await browser(), iam.iamApi, "POST", OTP_START, {
          email: limitedEmail,
        });
        expect(sixth.status, sixth.raw).toBe(429);
        expect(sixth.json.error).toBe("otp_rate_limited");
        expect(Number(headerValue(sixth, "retry-after"))).toBeGreaterThan(0);
      });
    } finally {
      try {
        if (recorded) await switches(recorded);
      } finally {
        if (api && createdUserId) {
          const deactivated = await deactivateUser(api, createdUserId);
          test.info().annotations.push({
            type: "822-cleanup",
            description: `step 4 user deactivate HTTP ${deactivated.status}`,
          });
        }
        await Promise.all(browsers.map((b) => b.dispose()));
      }
    }
  });
});
