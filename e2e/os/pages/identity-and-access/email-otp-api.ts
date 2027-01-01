import {
  expect,
  type APIRequestContext,
  type Page,
  type PlaywrightWorkerArgs,
} from "@playwright/test";
import { isSignupSettingsRead, openSignupTabFlow } from "./settings";

// blocks-iam#822 (spec §10) moved to project `test`: the console's IAM calls, replayed for the
// settings and user reads, and anonymous "browsers" that call the email code (OTP) API with only
// the project key. Nothing here prints, attaches or puts in an assertion message a header value,
// a cookie, the project key or a code.

export type SignUpSettings = {
  isEmailPasswordSignUpEnabled: boolean;
  isSSoSignUpEnabled: boolean;
  isEmailOtpSignUpEnabled?: boolean;
  defaultRolesForNewUser?: string[];
  defaultPermissionsForNewUser?: string[];
};

export type LoginPolicy = {
  allowEmbedded: boolean;
  allowOidc: boolean;
  allowPassword: boolean;
  allowSocial: boolean;
  allowEmailOtp?: boolean;
};

export type ApiAnswer<T = Record<string, unknown>> = {
  status: number;
  json: T;
  raw: string;
  headers: { name: string; value: string }[];
};

export const SIGNUP_SETTINGS = "iam/signup-settings";
export const LOGIN_POLICY = "iam/login-policy";
export const OTP_START = "auth/otp/start";
export const OTP_RESEND = "auth/otp/resend";
export const OTP_VERIFY = "auth/otp/verify";
export const LOGIN_OPTIONS = "auth/login-options";

const DROPPED_HEADERS = /^(cookie|host|content-length|accept-encoding|connection|sec-.*|:.*)$/i;

async function toAnswer<T>(res: Awaited<ReturnType<APIRequestContext["fetch"]>>) {
  const raw = await res.text();
  let json = {} as T;
  try {
    json = (raw ? JSON.parse(raw) : {}) as T;
  } catch {
    // Non-JSON body: assertions on raw still apply.
  }
  return { status: res.status(), json, raw, headers: res.headersArray() } as ApiAnswer<T>;
}

export type ConsoleIam = {
  /** `<BLOCKS_IAM_BASE_URL>/api`, from the console's own request. */
  iamApi: string;
  call: <T = Record<string, unknown>>(
    method: "GET" | "POST",
    path: string,
    body?: unknown,
  ) => Promise<ApiAnswer<T>>;
};

/**
 * Opens Settings → Signup and captures the console's own `GET …/iam/signup-settings/admin` (URL
 * and headers minus DROPPED_HEADERS, as `iamApiFlow` of the #414 spec). Later calls replay those
 * headers through the page's request client, so they act as the console does on project `test`.
 */
export async function consoleIamFlow(page: Page): Promise<ConsoleIam> {
  const read = page.waitForRequest(isSignupSettingsRead, { timeout: 30_000 });
  await openSignupTabFlow(page);
  const req = await read;
  const iamApi = req.url().split("/iam/signup-settings")[0];
  const headers: Record<string, string> = { "content-type": "application/json" };
  for (const [key, value] of Object.entries(await req.allHeaders())) {
    if (!DROPPED_HEADERS.test(key)) headers[key] = value;
  }
  return {
    iamApi,
    call: async (method, path, body) =>
      toAnswer(
        await page.request.fetch(`${iamApi}/${path}`, {
          method,
          headers,
          ...(body === undefined ? {} : { data: body }),
          failOnStatusCode: false,
        }),
      ),
  };
}

export async function readSignUpSettings(api: ConsoleIam) {
  const res = await api.call<SignUpSettings>("GET", `${SIGNUP_SETTINGS}/admin`);
  expect(res.status, `GET ${SIGNUP_SETTINGS}/admin HTTP ${res.status}`).toBe(200);
  return res.json;
}

export async function readLoginPolicy(api: ConsoleIam) {
  const res = await api.call<{ loginPolicy: LoginPolicy }>("GET", LOGIN_POLICY);
  expect(res.status, `GET ${LOGIN_POLICY} HTTP ${res.status}`).toBe(200);
  return res.json.loginPolicy;
}

/** Re-sends the stored sign-up settings without the new field, as an older client does (C16). */
export const saveSignUpSettingsWithoutOtp = (api: ConsoleIam, stored: SignUpSettings) =>
  api.call("POST", SIGNUP_SETTINGS, {
    isEmailPasswordSignUpEnabled: stored.isEmailPasswordSignUpEnabled,
    isSSoSignUpEnabled: stored.isSSoSignUpEnabled,
    defaultRolesForNewUserOnSignUp: stored.defaultRolesForNewUser ?? [],
    defaultPermissionsForNewUserOnSignUp: stored.defaultPermissionsForNewUser ?? [],
  });

/** Re-sends the stored four switches without allowEmailOtp, as an older client does (C16). */
export const saveLoginPolicyWithoutOtp = (api: ConsoleIam, stored: LoginPolicy) =>
  api.call("POST", LOGIN_POLICY, {
    allowEmbedded: stored.allowEmbedded,
    allowOidc: stored.allowOidc,
    allowPassword: stored.allowPassword,
    allowSocial: stored.allowSocial,
  });

/** The id of the user with exactly this email in project `test`, or undefined. */
export async function findUserId(api: ConsoleIam, email: string) {
  const list = await api.call<{ data?: Record<string, unknown>[] }>("POST", "iam/users", {
    page: 0,
    pageSize: 10,
    filter: { email, name: "" },
  });
  expect(list.status, `POST iam/users HTTP ${list.status}`).toBe(200);
  const hit = (list.json.data ?? []).find(
    (u) => String(u.email ?? u.Email).toLowerCase() === email.toLowerCase(),
  );
  return hit ? String(hit.itemId ?? hit.ItemId) : undefined;
}

/** Creates a user without any mail (admin API, as the console's invite) and returns its id. */
export async function createSilentUser(api: ConsoleIam, email: string) {
  const created = await api.call("POST", "iam/users/create", {
    email,
    firstName: "E2E",
    lastName: "Otp",
    organizationId: "default",
    roles: [],
    permissions: [],
    sendMail: false,
    notifyUser: false,
  });
  expect(created.status, `POST iam/users/create HTTP ${created.status}`).toBe(200);
  const id = await findUserId(api, email);
  expect(id, "step 4 user").toBeTruthy();
  return id as string;
}

export const deactivateUser = (api: ConsoleIam, userId: string) =>
  api.call("POST", "iam/users/deactivate", { userId });

/**
 * One anonymous browser: a request context with its own cookie jar and only the project key,
 * as the app's own login form calls IAM.
 */
export const newAnonymousBrowser = (
  playwright: PlaywrightWorkerArgs["playwright"],
  projectKey: string,
) =>
  playwright.request.newContext({
    storageState: { cookies: [], origins: [] },
    extraHTTPHeaders: { "x-blocks-key": projectKey, accept: "application/json" },
  });

export async function anonymousCall(
  browser: APIRequestContext,
  iamApi: string,
  method: "GET" | "POST",
  path: string,
  body?: unknown,
) {
  return toAnswer<Record<string, unknown>>(
    await browser.fetch(`${iamApi}/${path}`, {
      method,
      ...(body === undefined ? {} : { data: body }),
      failOnStatusCode: false,
    }),
  );
}

/** Header names that differ per response by nature, left out of the C6 comparison. */
const VOLATILE_HEADERS = new Set([
  "date",
  "x-request-id",
  "request-id",
  "x-correlation-id",
  "traceparent",
  "content-length",
]);

export const headerNames = (answer: ApiAnswer) =>
  [...new Set(answer.headers.map((h) => h.name.toLowerCase()))]
    .filter((name) => !VOLATILE_HEADERS.has(name))
    .sort();

export const headerValue = (answer: ApiAnswer, name: string) =>
  answer.headers.find((h) => h.name.toLowerCase() === name)?.value;

/** The `Set-Cookie` value of the browser cookie `blocks-email-otp-{tenantId}`. */
export const otpCookie = (answer: ApiAnswer, tenantId: string) =>
  answer.headers.find(
    (h) =>
      h.name.toLowerCase() === "set-cookie" && h.value.startsWith(`blocks-email-otp-${tenantId}=`),
  )?.value;

/** A 6-digit code; the chance of hitting the real one is one in a million per try (rerun if so). */
export const anyCode = (n: number) => String(100000 + ((n * 7919) % 900000));

export function failOnCaptcha(answer: ApiAnswer) {
  if (answer.json.error === "captcha_enabled" || answer.json.error === "captcha_invalid") {
    throw new Error(
      "Project test enforces captcha: this spec cannot call auth/otp/start. Captcha settings were not changed.",
    );
  }
}

export async function timed<T>(run: () => Promise<T>): Promise<[T, number]> {
  const started = performance.now();
  const result = await run();
  return [result, performance.now() - started];
}

export function p95(values: number[]) {
  const sorted = [...values].sort((a, b) => a - b);
  return sorted[Math.ceil(0.95 * sorted.length) - 1];
}
