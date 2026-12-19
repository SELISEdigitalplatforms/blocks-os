import { createHash, randomBytes, randomUUID } from "crypto";
import {
  expect,
  type APIRequestContext,
  type BrowserContext,
  type Page,
  type PlaywrightWorkerArgs,
} from "@playwright/test";
import { readOsProject } from "../../../support/os-project";
import { navigateToIdentityProvidersFlow } from "./identity-providers";

/**
 * #414 §10 Part D: story #409 AC16 end to end on project `test` (D18).
 * Fixtures use reserved example.com names (RFC 2606). Nothing in this file prints, attaches or puts
 * in an assertion message a header value, a cookie, the project key or a secret (C24).
 */
export const AC16 = {
  entryName: "E2E 409 Microsoft",
  entryClientId: "e2e-409-microsoft",
  oidcClientName: "E2E 409 email-first",
  oidcClientRedirect: "https://portal.example.com/e2e-409/callback",
  mappedDomain: "e2e-sso-409.example.com",
  mappedEmail: "e2e@e2e-sso-409.example.com",
  unmappedEmail: "e2e@unmapped-409.example.com",
  microsoftWellKnownUrl:
    "https://login.microsoftonline.com/common/v2.0/.well-known/openid-configuration",
} as const;

/** Story #409 rule 12 defaults, used when the stored template has no (or a null) text. */
export const EMAIL_FIRST_DEFAULTS = {
  heading: "Sign in",
  emailLabel: "Email",
  continueButton: "Continue",
  providerChoiceHeading: "Choose how to sign in",
  redirectingMessage: "Taking you to {provider}…",
  signInAnotherWayLink: "Sign in another way",
  useDifferentEmailLink: "Use a different email",
  noMatchMessage: "We couldn't find a company sign-in for this email. Choose how to sign in.",
} as const;
export type EmailFirstTexts = Record<keyof typeof EMAIL_FIRST_DEFAULTS, string>;

const DROPPED_HEADERS = /^(cookie|host|content-length|accept-encoding|connection|sec-.*|:.*)$/i;

type Json = Record<string, unknown>;

/** Reads a key whatever its casing (IAM may serialise camel- or PascalCase). */
export function pick(source: unknown, key: string): unknown {
  if (!source || typeof source !== "object") return undefined;
  const wanted = key.toLowerCase();
  for (const [name, value] of Object.entries(source as Json)) {
    if (name.toLowerCase() === wanted) return value;
  }
  return undefined;
}

export type ProviderEntry = Json & {
  itemId: string;
  provider: string;
  displayName: string;
  clientId: string;
  isActive: boolean;
  wellKnownUrl?: string | null;
  redirectUris?: string[];
  domains?: string[] | null;
};

const asEntry = (raw: unknown) => raw as ProviderEntry;

export type IamApi = {
  /** `<BLOCKS_IAM_BASE_URL>/api`, from the console's own request. */
  iamApi: string;
  listProviders: () => Promise<ProviderEntry[]>;
  getProvider: (id: string) => Promise<ProviderEntry>;
  putProvider: (id: string, body: Json) => Promise<void>;
  getAuthConfig: () => Promise<Json>;
  getOidcTemplate: () => Promise<Json | null>;
};

/**
 * Captures the console's own `GET …/auth/identity-providers` (URL and headers minus
 * DROPPED_HEADERS, as `oidcClientsApiFlow`) and replays it for the other IAM calls through the
 * page's request client. Headers are never logged.
 */
export async function iamApiFlow(page: Page): Promise<IamApi> {
  const listRequest = page.waitForRequest(
    (req) => req.method() === "GET" && /\/auth\/identity-providers\/?(\?.*)?$/.test(req.url()),
    { timeout: 30_000 },
  );
  await navigateToIdentityProvidersFlow(page);
  const req = await listRequest;
  const iamApi = req.url().split("/auth/identity-providers")[0];
  const headers: Record<string, string> = { "content-type": "application/json" };
  for (const [key, value] of Object.entries(await req.allHeaders())) {
    if (!DROPPED_HEADERS.test(key)) headers[key] = value;
  }

  const getJson = async (path: string, what: string) => {
    const res = await page.request.get(`${iamApi}/${path}`, { headers });
    expect(res.status(), `${what} HTTP ${res.status()}`).toBe(200);
    return (await res.json()) as Json;
  };

  return {
    iamApi,
    listProviders: async () =>
      (
        (pick(await getJson("auth/identity-providers", "GET auth/identity-providers"), "data") ??
          []) as unknown[]
      ).map(asEntry),
    getProvider: async (id) =>
      asEntry(
        pick(
          await getJson(`auth/identity-providers/${id}`, "GET auth/identity-providers/{id}"),
          "data",
        ),
      ),
    putProvider: async (id, body) => {
      const res = await page.request.put(`${iamApi}/auth/identity-providers/${id}`, {
        headers,
        data: body,
      });
      expect(res.status(), `PUT auth/identity-providers/{id} HTTP ${res.status()}`).toBe(200);
    },
    getAuthConfig: () => getJson("auth/config", "GET auth/config"),
    getOidcTemplate: async () =>
      (pick(await getJson("oidc-template", "GET oidc-template"), "template") ??
        null) as Json | null,
  };
}

/** The Microsoft entry with the fixture name, if listed. */
export async function findAc16Entry(api: IamApi) {
  return (await api.listProviders()).find(
    (entry) => entry.provider === "microsoft" && entry.displayName === AC16.entryName,
  );
}

/** Differences from the D18 set-up (C21); the project key is never part of the text. */
export function entryDifferences(entry: ProviderEntry, loginRedirectSuffix: string) {
  const differences: string[] = [];
  if (!entry.isActive) differences.push("the entry is inactive");
  if (entry.clientId !== AC16.entryClientId) differences.push(`client id is "${entry.clientId}"`);
  if (entry.wellKnownUrl !== AC16.microsoftWellKnownUrl) {
    differences.push(`well-known URL is "${entry.wellKnownUrl ?? ""}"`);
  }
  if (!(entry.redirectUris ?? []).some((uri) => uri.endsWith(loginRedirectSuffix))) {
    differences.push(
      "no IAM login redirect URI (/oidc/microsoft/callback/<project key>) is listed",
    );
  }
  return differences;
}

/** Clears the entry's domains with the console's edit shape and reads them back as [] (C19, C20). */
export async function clearDomainsFlow(api: IamApi, id: string) {
  const item = await api.getProvider(id);
  await api.putProvider(id, { ...item, clientSecret: "", protocol: "oidc", domains: [] });
  expect((await api.getProvider(id)).domains ?? [], "domains read back after clearing").toEqual([]);
}

/** The project's x-blocks-key from the Overview's copy button (as column-value-309.spec.ts). */
export async function readProjectKeyFlow(page: Page) {
  const dashboardUrl = readOsProject()?.dashboardUrl;
  expect(dashboardUrl, "os project fixture").toBeTruthy();
  await page.goto(dashboardUrl!, { waitUntil: "domcontentloaded" });
  const keyRow = page.getByRole("main").getByText("X-Blocks-Key:", { exact: true }).locator("..");
  await expect(keyRow).toBeVisible({ timeout: 30_000 });
  await page.context().grantPermissions(["clipboard-read", "clipboard-write"]);
  await keyRow.getByRole("button").click();
  await expect
    .poll(
      async () => /^[^*\s]{6,}$/.test(await page.evaluate(() => navigator.clipboard.readText())),
      { timeout: 10_000, message: "project key copied" },
    )
    .toBe(true);
  return page.evaluate(() => navigator.clipboard.readText());
}

/** A cookie-less request context that only carries the project key (C22). */
export async function anonymousIamFlow(
  playwright: PlaywrightWorkerArgs["playwright"],
  iamApi: string,
  projectKey: string,
) {
  const anonymous = await playwright.request.newContext({
    storageState: { cookies: [], origins: [] },
    extraHTTPHeaders: { "x-blocks-key": projectKey },
  });
  await expectAnonymousFlow(anonymous, iamApi);
  return anonymous;
}

/** The anonymous caller cannot read the console-only `GET auth/identity-providers` (C22). */
export async function expectAnonymousFlow(anonymous: APIRequestContext, iamApi: string) {
  const probe = await anonymous.get(`${iamApi}/auth/identity-providers`, {
    failOnStatusCode: false,
  });
  if (probe.status() === 200) throw new Error("caller is not anonymous");
  expect([401, 403], "anonymous probe status").toContain(probe.status());
}

/**
 * `GET auth/login-options?client_id=…` (the IAM login page's options for that OIDC client) as the
 * anonymous caller. The endpoint is anonymous: IAM takes the project from the `x-blocks-key` header,
 * so it is asked with project test's key, as the login page asks, not with the console session's
 * headers (post-merge E2E of #414, 2026-12-15: those were answered for another project).
 */
export async function getLoginOptions(
  anonymous: APIRequestContext,
  iamApi: string,
  clientId: string,
) {
  const res = await anonymous.get(
    `${iamApi}/auth/login-options?client_id=${encodeURIComponent(clientId)}`,
  );
  expect(res.status(), `GET auth/login-options HTTP ${res.status()}`).toBe(200);
  return (await res.json()) as Json;
}

/** `POST auth/login-options/by-email` as the anonymous caller; returns the body and the duration. */
export async function lookupByEmail(anonymous: APIRequestContext, iamApi: string, body: Json) {
  const started = Date.now();
  const res = await anonymous.post(`${iamApi}/auth/login-options/by-email`, { data: body });
  const ms = Date.now() - started;
  expect(res.status(), `by-email HTTP ${res.status()}`).toBe(200);
  return { body: (await res.json()) as Json, ms };
}

/** Normalises a lookup answer to `{ method, providers }` with camelCase item keys. */
export function lookupAnswer(body: Json) {
  const providers = ((pick(body, "providers") ?? []) as Json[]).map(ssoItem);
  return {
    keys: Object.keys(body)
      .map((k) => k.toLowerCase())
      .sort(),
    method: pick(body, "method"),
    providers,
  };
}

/** An ssoInfo / providers item with camelCase keys (exactly the four of story rule 5). */
export function ssoItem(item: Json) {
  return {
    keys: Object.keys(item)
      .map((k) => k.toLowerCase())
      .sort(),
    provider: pick(item, "provider"),
    displayName: pick(item, "displayName"),
    icon: pick(item, "icon"),
    clientId: pick(item, "clientId"),
  };
}

/** The Email first texts the login page should show: stored ones, else the rule 12 defaults. */
export function expectedEmailFirstTexts(template: Json | null): EmailFirstTexts {
  const stored = (pick(pick(template, "pages"), "emailFirst") ?? {}) as Json;
  const texts = { ...EMAIL_FIRST_DEFAULTS } as EmailFirstTexts;
  for (const key of Object.keys(texts) as (keyof EmailFirstTexts)[]) {
    const value = pick(stored, key);
    if (typeof value === "string" && value.trim() !== "") texts[key] = value;
  }
  return texts;
}

const base64Url = (buffer: Buffer) =>
  buffer.toString("base64").replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");

/** A fresh `/oidc/authorize` URL for the E2E OIDC client (new state, nonce and PKCE verifier). */
export function authorizeUrl(iamApi: string, oidcClient: string, projectKey: string) {
  const verifier = base64Url(randomBytes(32));
  const challenge = base64Url(createHash("sha256").update(verifier).digest());
  const query = new URLSearchParams({
    client_id: oidcClient,
    response_type: "code",
    redirect_uri: AC16.oidcClientRedirect,
    scope: "openid",
    state: randomUUID(),
    nonce: randomUUID(),
    code_challenge: challenge,
    code_challenge_method: "S256",
    tenant_id: projectKey,
  });
  return `${iamApi}/oidc/authorize?${query.toString()}`;
}

/**
 * Routes every login.microsoftonline.com request of the context to a local "E2E stop" page and
 * records its URL; set before any navigation, so nothing reaches Microsoft.
 */
export async function stopMicrosoftFlow(context: BrowserContext) {
  const seen: URL[] = [];
  await context.route("https://login.microsoftonline.com/**", async (route) => {
    seen.push(new URL(route.request().url()));
    await route.fulfill({ status: 200, contentType: "text/plain", body: "E2E stop" });
  });
  return seen;
}

/** True when a recorded Microsoft URL carries the mapped email and the entry's client id. */
export const isAc16MicrosoftStart = (url: URL) =>
  url.searchParams.get("login_hint") === AC16.mappedEmail &&
  url.searchParams.get("client_id") === AC16.entryClientId;

/** Opens the login page's email step; checks it landed on /oidc/login for the project (H19). */
export async function openEmailStepFlow(
  loginPage: Page,
  url: string,
  projectKey: string,
  texts: EmailFirstTexts,
) {
  await loginPage.goto(url, { waitUntil: "domcontentloaded" });
  await expect
    .poll(
      () => {
        const current = new URL(loginPage.url());
        return (
          /\/oidc\/login\/?$/.test(current.pathname) &&
          current.searchParams.get("tenant_id") === projectKey
        );
      },
      { timeout: 30_000, message: "the authorize request lands on /oidc/login for project test" },
    )
    .toBe(true);
  const email = loginPage.locator("#oidc-email-first");
  await expect(email).toBeVisible({ timeout: 30_000 });
  await expect(loginPage.getByLabel(texts.emailLabel, { exact: true })).toBeVisible();
  await expect(
    loginPage.getByRole("button", { name: texts.continueButton, exact: true }),
  ).toBeVisible();
  await expect(loginPage.locator("#oidc-password")).toBeHidden();
  return email;
}

/** The secret for a newly created entry: random at run time, never stored or printed. */
export const runTimeSecret = () => `e2e-dummy-${randomUUID()}`;
