import type { APIRequestContext, BrowserContext } from "@playwright/test";
import { expect, test } from "../../../support/test-base";
import {
  AC16,
  anonymousIamFlow,
  expectAnonymousFlow,
  getLoginOptions,
  authorizeUrl,
  clearDomainsFlow,
  entryDifferences,
  expectedEmailFirstTexts,
  findAc16Entry,
  iamApiFlow,
  isAc16MicrosoftStart,
  lookupAnswer,
  lookupByEmail,
  openEmailStepFlow,
  pick,
  readProjectKeyFlow,
  runTimeSecret,
  ssoItem,
  stopMicrosoftFlow,
  type IamApi,
} from "../../pages/secrets-and-configs/email-domain-sso";
import {
  addDomainChipFlow,
  domainChips,
  microsoftEntryRow,
  navigateToIdentityProvidersFlow,
  nextIdentityProviderWrite,
  openMicrosoftAddDialogFlow,
} from "../../pages/secrets-and-configs/identity-providers";
import { oidcClientsApiFlow } from "../../pages/secrets-and-configs/oidc";
import {
  emailFirstSwitch,
  iamSettingsFromAuthConfig,
  navigateToSettingsFlow,
  oidcSwitch,
  readAuthConfigOnLoadFlow,
  restoreIamSettingsFlow,
  saveIamTabFlow,
  setSwitchFlow,
  switchSettingsTabFlow,
  type IamSettingsTarget,
} from "../../pages/identity-and-access/settings";

/**
 * #414 §10 Part D: story #409 AC16 end to end on project `test` (D18): set-up, pre-clean, steps 1-7
 * and a `finally` cleanup that clears the domains, turns the switch off and puts OIDC back.
 * Identities (T11): the console session (`page`), a cookie-less caller with only the project key,
 * and a fresh browser for the IAM login page. Microsoft is never reached (routed locally).
 */
test.describe("flows", () => {
  test("Email-domain SSO routing: story #409 AC16 on project test", async ({
    page,
    browser,
    playwright,
  }, testInfo) => {
    test.setTimeout(300_000);

    let start: Omit<IamSettingsTarget, "emailFirstSignIn"> | undefined;
    let api: IamApi | undefined;
    let projectKey = "";
    let entryId: string | undefined;
    let oidcClient = "";
    let loginRedirectSuffix = "";
    let loginRedirectUri = "";
    let anonymous: APIRequestContext | undefined;
    let loginBrowser: BrowserContext | undefined;
    let oidcPassword = false;
    const durations: number[] = [];
    let mainError: unknown;

    try {
      await test.step("0. Start: read the IAM settings, the API helper and the project key", async () => {
        await navigateToSettingsFlow(page);
        const stored = await readAuthConfigOnLoadFlow(page);
        start = {
          isOidcEnabled: stored.isOidcEnabled,
          accountActionBaseUrl: stored.accountActionBaseUrl,
          useAccountActionBaseUrlAsDefault: stored.useAccountActionBaseUrlAsDefault,
        };
        api = await iamApiFlow(page);
        projectKey = await readProjectKeyFlow(page);
        loginRedirectSuffix = `/oidc/microsoft/callback/${projectKey}`;
      });

      await test.step("1. Set-up: the E2E Microsoft entry, the E2E OIDC client, the policy (C21)", async () => {
        let entry = await findAc16Entry(api!);
        if (!entry) {
          await navigateToIdentityProvidersFlow(page);
          await openMicrosoftAddDialogFlow(page, {
            displayName: AC16.entryName,
            clientId: AC16.entryClientId,
            clientSecret: runTimeSecret(),
          });
          await page
            .getByRole("dialog")
            .getByRole("button", { name: "Add Provider", exact: true })
            .click();
          await expect(
            page.getByText("Identity provider created successfully").first(),
          ).toBeVisible({
            timeout: 15_000,
          });
          entry = await findAc16Entry(api!);
          expect(entry, "the E2E Microsoft entry is listed after create").toBeTruthy();
        }
        entryId = entry!.itemId;
        const differences = entryDifferences(entry!, loginRedirectSuffix);
        if (differences.length) {
          throw new Error(
            `E2E Microsoft entry is not set up as D18 requires: ${differences.join("; ")}`,
          );
        }
        loginRedirectUri = entry!.redirectUris!.find((uri) => uri.endsWith(loginRedirectSuffix))!;

        const clients = await oidcClientsApiFlow(page);
        const clientItemId =
          (await clients.idByName(AC16.oidcClientName)) ??
          (await clients.create({
            clientDisplayName: AC16.oidcClientName,
            redirectUris: [AC16.oidcClientRedirect],
            clientType: "public",
            useTokensCookie: true,
          }));
        const client = (await clients.get(clientItemId)) as Record<string, unknown>;
        const clientDifferences: string[] = [];
        if (client.isActive !== true) clientDifferences.push("the client is inactive");
        const uris = (client.redirectUris as string[] | undefined) ?? [];
        if (uris.length !== 1 || uris[0] !== AC16.oidcClientRedirect) {
          clientDifferences.push(`redirect URIs are ${JSON.stringify(uris)}`);
        }
        if (clientDifferences.length) {
          throw new Error(
            `E2E OIDC client is not set up as D18 requires: ${clientDifferences.join("; ")}`,
          );
        }
        oidcClient = String(pick(client, "clientId") ?? "");
        expect(oidcClient, "the E2E OIDC client has a client id").not.toBe("");

        // As the login page asks: anonymously, with project test's key (C22).
        anonymous = await anonymousIamFlow(playwright, api!.iamApi, projectKey);
        const options = await getLoginOptions(anonymous, api!.iamApi, oidcClient);
        const offered = ((pick(options, "ssoInfo") ?? []) as Record<string, unknown>[]).some(
          (item) => pick(item, "clientId") === AC16.entryClientId,
        );
        if (!offered) {
          throw new Error(
            "project test's login policy does not offer the E2E entry for the E2E client",
          );
        }
      });

      await test.step("2. Pre-clean: domains and the switch from a killed run (C19)", async () => {
        if (((await api!.getProvider(entryId!)).domains ?? []).length) {
          await clearDomainsFlow(api!, entryId!);
        }
        if (iamSettingsFromAuthConfig(await api!.getAuthConfig()).emailFirstSignIn) {
          await restoreIamSettingsFlow(page, { ...start!, emailFirstSignIn: false });
          const readBack = iamSettingsFromAuthConfig(await api!.getAuthConfig());
          expect(readBack.emailFirstSignIn, "switch off after pre-clean").toBe(false);
          expect(readBack.isOidcEnabled, "OIDC as found after pre-clean").toBe(
            start!.isOidcEnabled,
          );
        }
      });

      await test.step("3. AC16 step 1: add the mapped domain in the dialog (H16)", async () => {
        await navigateToIdentityProvidersFlow(page);
        await microsoftEntryRow(page, AC16.entryName)
          .getByRole("button", { name: "Edit provider" })
          .click();
        await expect(page.getByRole("heading", { name: "Edit Identity Provider" })).toBeVisible({
          timeout: 10_000,
        });
        await addDomainChipFlow(page, "E2E-SSO-409.Example.com");
        expect(await domainChips(page)).toEqual([AC16.mappedDomain]);
        const update = nextIdentityProviderWrite(page, "PUT");
        await page
          .getByRole("dialog")
          .getByRole("button", { name: "Save Changes", exact: true })
          .click();
        expect((await update).domains).toEqual([AC16.mappedDomain]);
        await expect(page.getByText("Identity provider updated successfully").first()).toBeVisible({
          timeout: 15_000,
        });
      });

      await test.step("4. AC16 step 2: the console session reads the domain back (H16)", async () => {
        expect((await api!.getProvider(entryId!)).domains).toEqual([AC16.mappedDomain]);
        expect((await findAc16Entry(api!))?.domains).toEqual([AC16.mappedDomain]);
      });

      await test.step("5. AC16 step 3: the anonymous lookup routes the mapped email (H17, C22, C23)", async () => {
        await expectAnonymousFlow(anonymous!, api!.iamApi);
        const expectedItem = {
          keys: ["clientid", "displayname", "icon", "provider"],
          provider: "microsoft",
          displayName: AC16.entryName,
          icon: expect.any(String),
          clientId: AC16.entryClientId,
        };

        const embedded = await lookupByEmail(anonymous!, api!.iamApi, {
          email: AC16.mappedEmail,
          oidcClientId: oidcClient,
        });
        durations.push(embedded.ms);
        expect(lookupAnswer(embedded.body)).toEqual({
          keys: ["method", "providers"],
          method: "provider",
          providers: [expectedItem],
        });

        const loginPage = await lookupByEmail(anonymous!, api!.iamApi, {
          email: AC16.mappedEmail,
          client_id: oidcClient,
        });
        durations.push(loginPage.ms);
        const answer = lookupAnswer(loginPage.body);
        expect(answer).toEqual({
          keys: ["method", "providers"],
          method: "provider",
          providers: [expectedItem],
        });
        const ssoInfo = (
          (pick(await getLoginOptions(anonymous!, api!.iamApi, oidcClient), "ssoInfo") ??
            []) as Record<string, unknown>[]
        )
          .map(ssoItem)
          .find((item) => item.clientId === AC16.entryClientId);
        expect(answer.providers[0]).toEqual(ssoInfo);

        const unmapped = await lookupByEmail(anonymous!, api!.iamApi, {
          email: AC16.unmappedEmail,
          client_id: oidcClient,
        });
        expect(lookupAnswer(unmapped.body)).toEqual({
          keys: ["method", "providers"],
          method: "password",
          providers: [],
        });
        testInfo.annotations.push({
          type: "by-email durations (ms)",
          description: durations.join(", "),
        });
      });

      await test.step("6. AC16 step 4: the anonymous provider start carries the login hint (H18)", async () => {
        const res = await anonymous!.post(`${api!.iamApi}/auth/social/initiate`, {
          data: {
            clientId: AC16.entryClientId,
            redirectUri: loginRedirectUri,
            loginHint: AC16.mappedEmail,
          },
        });
        expect(res.status(), `social/initiate HTTP ${res.status()}`).toBe(200);
        const authorization = new URL(String(pick(await res.json(), "authorizationUrl") ?? ""));
        expect(authorization.host).toBe("login.microsoftonline.com");
        expect(authorization.searchParams.get("login_hint")).toBe(AC16.mappedEmail);
        expect(authorization.searchParams.get("client_id")).toBe(AC16.entryClientId);
      });

      let seen: URL[] = [];
      let texts = expectedEmailFirstTexts(null);
      await test.step("7. AC16 step 5: switch on; the login page asks for the email first (H19)", async () => {
        await navigateToSettingsFlow(page);
        await switchSettingsTabFlow(page, "IAM");
        await setSwitchFlow(oidcSwitch(page), true);
        await setSwitchFlow(emailFirstSwitch(page), true);
        const body = await saveIamTabFlow(page);
        expect(body.isOidcEnabled).toBe(true);
        expect(body.emailFirstSignIn).toBe(true);

        let signInOidc: unknown;
        await expect
          .poll(
            async () => {
              const res = await anonymous!.get(
                `${api!.iamApi}/auth/login-options?client_id=${encodeURIComponent(oidcClient)}`,
              );
              signInOidc = pick(pick(await res.json().catch(() => ({})), "signIn"), "oidc");
              return pick(signInOidc, "emailFirst") === true;
            },
            { timeout: 15_000, message: "rule 10 not met on project test" },
          )
          .toBe(true)
          .catch((error: unknown) => {
            throw new Error(
              `rule 10 not met on project test: signIn.oidc is ${JSON.stringify(signInOidc)} (${String(error)})`,
            );
          });
        oidcPassword = pick(signInOidc, "password") === true;

        texts = expectedEmailFirstTexts(await api!.getOidcTemplate());
        loginBrowser = await browser.newContext({
          storageState: { cookies: [], origins: [] },
          viewport: { width: 1280, height: 800 },
        });
        seen = await stopMicrosoftFlow(loginBrowser);
        const loginPage = await loginBrowser.newPage();
        await openEmailStepFlow(
          loginPage,
          authorizeUrl(api!.iamApi, oidcClient, projectKey),
          projectKey,
          texts,
        );
        const file = testInfo.outputPath("d-login-step-1.png");
        await loginPage.screenshot({ path: file, fullPage: true, animations: "disabled" });
        await testInfo.attach("d-login-step-1", { path: file, contentType: "image/png" });
      });

      await test.step("8. AC16 step 6: the mapped email goes to Microsoft with the hint (H20)", async () => {
        const loginPage = loginBrowser!.pages()[0];
        await loginPage.locator("#oidc-email-first").fill(AC16.mappedEmail);
        await loginPage.getByRole("button", { name: texts.continueButton, exact: true }).click();
        await expect
          .poll(() => seen.some(isAc16MicrosoftStart), {
            timeout: 30_000,
            message: "no Microsoft navigation: no match, or the lookup took longer than 10 s (D20)",
          })
          .toBe(true);
        await expect(loginPage.getByText("E2E stop")).toBeVisible({ timeout: 15_000 });
      });

      await test.step("9. AC16 step 7: an unmapped email shows step 2 (H21)", async () => {
        const before = seen.length;
        const loginPage = await loginBrowser!.newPage();
        const email = await openEmailStepFlow(
          loginPage,
          authorizeUrl(api!.iamApi, oidcClient, projectKey),
          projectKey,
          texts,
        );
        await email.fill(AC16.unmappedEmail);
        await loginPage.getByRole("button", { name: texts.continueButton, exact: true }).click();
        await expect(loginPage.locator("#oidc-email")).toHaveValue(AC16.unmappedEmail, {
          timeout: 30_000,
        });
        await expect(
          loginPage.getByRole("button", { name: texts.useDifferentEmailLink, exact: true }),
        ).toBeVisible();
        if (oidcPassword) {
          await expect(loginPage.locator("#oidc-password")).toBeVisible();
        } else {
          await expect(loginPage.getByText(texts.noMatchMessage, { exact: true })).toBeVisible();
        }
        expect(seen.length, "no Microsoft request for the unmapped email").toBe(before);

        const file = testInfo.outputPath("d-login-step-2.png");
        await loginPage.screenshot({ path: file, fullPage: true, animations: "disabled" });
        await testInfo.attach("d-login-step-2", { path: file, contentType: "image/png" });
      });
    } catch (error) {
      mainError = error;
    }

    // Cleanup (C20): every part on its own, after the steps whatever their outcome; the first
    // failure (the run's, else the cleanup's) is reported.
    const errors: unknown[] = [];
    const attempt = async (part: () => Promise<unknown>) => {
      try {
        await part();
      } catch (error) {
        errors.push(error);
      }
    };
    await attempt(async () => {
      await loginBrowser?.close();
      await anonymous?.dispose();
    });
    await attempt(async () => {
      if (api && entryId && ((await api.getProvider(entryId)).domains ?? []).length) {
        await clearDomainsFlow(api, entryId);
      }
    });
    await attempt(async () => {
      if (start) await restoreIamSettingsFlow(page, { ...start, emailFirstSignIn: false });
    });
    await attempt(async () => {
      if (api && entryId) {
        expect((await api.getProvider(entryId)).domains ?? [], "domains after cleanup").toEqual([]);
      }
      if (api && start) {
        const readBack = iamSettingsFromAuthConfig(await api.getAuthConfig());
        expect(readBack.emailFirstSignIn, "switch off after cleanup").toBe(false);
        expect(readBack.isOidcEnabled, "OIDC as found after cleanup").toBe(start.isOidcEnabled);
      }
    });
    for (const error of errors) console.warn(`[email-domain-sso] cleanup: ${String(error)}`);
    if (mainError) throw mainError;
    if (errors.length) throw errors[0];
  });
});
