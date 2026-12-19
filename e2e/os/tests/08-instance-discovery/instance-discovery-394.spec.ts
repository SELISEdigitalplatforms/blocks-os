import { expect, request, test, type APIRequestContext } from "@playwright/test";
import { e2eBaseUrl } from "../../../support/env";

/**
 * Instance discovery (#394, spec §10): the public `/.well-known/blocks.json` document on the os host.
 *
 * Read-only and anonymous: every call goes through a fresh request context without the suite's storage
 * state, and nothing is written. Step 3 starts a device authorization for the published CLI client that is
 * never approved and expires unused.
 *
 * Expected values come from the host itself at run time (its `/runtime-config.js` and the document). The
 * environment-specific name and CLI client id can be pinned with `E2E_DISCOVERY_INSTANCE_NAME` and
 * `E2E_DISCOVERY_CLI_CLIENT_ID`; without them the test checks their shape, and step 3 proves the published
 * CLI client is registered.
 */
const DISCOVERY_PATH = "/.well-known/blocks.json";

/** §6: the allowlist, in document order (C2). */
const DOCUMENT_KEYS = [
  "schemaVersion",
  "name",
  "serviceVersion",
  "platformVersion",
  "apiBaseUrl",
  "apiRouting",
  "iamBaseUrl",
  "osBaseUrl",
  "rootTenantId",
  "oidcDiscoveryUrl",
  "clients",
];
const CLIENT_KEYS = ["cli", "console", "localization"];
const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

const expectedName = process.env.E2E_DISCOVERY_INSTANCE_NAME?.trim();
const expectedCliClientId = process.env.E2E_DISCOVERY_CLI_CLIENT_ID?.trim();

type DiscoveryDocument = {
  schemaVersion: number;
  name: string | null;
  serviceVersion: string;
  platformVersion: string | null;
  apiBaseUrl: string;
  apiRouting: string;
  iamBaseUrl: string;
  osBaseUrl: string | null;
  rootTenantId: string;
  oidcDiscoveryUrl: string;
  clients: { cli: string | null; console: string | null; localization: string | null };
};

const withoutTrailingSlash = (url: string) => url.replace(/\/+$/, "");

/** One value of the console's `window.__BLOCKS_ENV__` (the first, as the console reads it). */
function runtimeValue(script: string, key: string): string {
  const match = new RegExp(`\\b${key}:\\s*"([^"]*)"`).exec(script);
  expect(match, `${key} in /runtime-config.js`).not.toBeNull();
  return match![1];
}

test.describe("Instance discovery document (#394)", () => {
  let api: APIRequestContext;

  test.beforeAll(async () => {
    api = await request.newContext({
      baseURL: e2eBaseUrl(),
      storageState: { cookies: [], origins: [] },
    });
  });

  test.afterAll(async () => {
    await api.dispose();
  });

  async function getDocument(): Promise<DiscoveryDocument> {
    const response = await api.get(DISCOVERY_PATH);
    expect(response.status()).toBe(200);
    return (await response.json()) as DiscoveryDocument;
  }

  test("step 1: the document matches the host's own configuration (H1, H2, H4, H6, H7, C2, C5)", async () => {
    const response = await api.get(DISCOVERY_PATH);
    expect(response.status()).toBe(200);
    // C5: JSON, never the console shell.
    expect(response.headers()["content-type"]).toMatch(/^application\/json/);
    const text = await response.text();
    expect(text).not.toContain("<html");
    const document = JSON.parse(text) as DiscoveryDocument;

    // C2: exactly the allowlisted keys.
    expect(Object.keys(document)).toEqual(DOCUMENT_KEYS);
    expect(Object.keys(document.clients)).toEqual(CLIENT_KEYS);

    expect(document.schemaVersion).toBe(1);
    expect(document.serviceVersion).toBe("v4");
    expect(document.apiRouting).toBe("gateway");
    // H7: null until the release pipeline writes it; a trimmed string after that.
    if (document.platformVersion !== null) {
      expect(document.platformVersion).toBe(document.platformVersion.trim());
      expect(document.platformVersion).not.toBe("");
    }
    expect(document.osBaseUrl).toBe(withoutTrailingSlash(e2eBaseUrl()));
    if (expectedName) expect(document.name).toBe(expectedName);
    else expect(document.name?.trim()).toBeTruthy();
    // H6: the published CLI client.
    if (expectedCliClientId) expect(document.clients.cli).toBe(expectedCliClientId);
    else expect(document.clients.cli ?? "").toMatch(GUID);

    // H2, H4: the same values the console's runtime config receives on this host.
    const runtimeConfig = await api.get("/runtime-config.js");
    expect(runtimeConfig.status()).toBe(200);
    const script = await runtimeConfig.text();
    expect(document.rootTenantId).toBe(runtimeValue(script, "BLOCKS_X_BLOCKS_KEY"));
    expect(document.iamBaseUrl).toBe(
      withoutTrailingSlash(runtimeValue(script, "BLOCKS_IAM_BASE_URL")),
    );
    expect(document.apiBaseUrl).toBe(
      withoutTrailingSlash(runtimeValue(script, "BLOCKS_PUBLIC_API_BASE_URL")),
    );
  });

  test("steps 2-3: OIDC discovery and a device authorization for the published CLI client (H5, A3)", async () => {
    const document = await getDocument();
    expect(document.oidcDiscoveryUrl).toBe(
      `${document.iamBaseUrl}/${document.rootTenantId}/.well-known/openid-configuration`,
    );

    // H5: the OIDC metadata answers and offers the device flow.
    const metadataResponse = await api.get(document.oidcDiscoveryUrl);
    expect(metadataResponse.status()).toBe(200);
    const metadata = (await metadataResponse.json()) as { device_authorization_endpoint?: string };
    expect(metadata.device_authorization_endpoint).toBeTruthy();

    // A3: the published CLI client is registered for the device flow. Never approved; the code expires.
    const authorization = await api.post(metadata.device_authorization_endpoint!, {
      form: { client_id: document.clients.cli ?? "", scope: "openid offline_access" },
      headers: { "x-blocks-key": document.rootTenantId },
    });
    expect(authorization.status()).toBe(200);
    const body = (await authorization.json()) as { user_code?: string };
    expect(body.user_code).toBeTruthy();
  });

  test("step 4: caching and CORS headers whatever the origin, and HEAD (H10, H11, C12)", async () => {
    const plain = await api.get(DISCOVERY_PATH);
    const withOrigin = await api.get(DISCOVERY_PATH, {
      headers: { Origin: new URL(e2eBaseUrl()).origin },
    });

    for (const response of [plain, withOrigin]) {
      expect(response.status()).toBe(200);
      const headers = response.headers();
      expect(headers["cache-control"]).toBe("public, max-age=300");
      // C12: Genesis's CORS never runs, so no origin echo and no credentials.
      expect(headers["access-control-allow-origin"]).toBe("*");
      expect(headers["access-control-allow-credentials"]).toBeUndefined();
      // The proxy in front of dev repeats this header on every route ("nosniff, nosniff"); every value
      // must still be nosniff (post-merge E2E, 2026-12-15).
      const noSniff = (headers["x-content-type-options"] ?? "").split(",").map((v) => v.trim());
      expect(noSniff.length).toBeGreaterThan(0);
      expect(
        noSniff.every((v) => v === "nosniff"),
        noSniff.join(", "),
      ).toBe(true);
    }

    const head = await api.head(DISCOVERY_PATH);
    expect(head.status()).toBe(200);
    expect((await head.body()).length).toBe(0);
    expect(head.headers()["content-type"]).toBe(plain.headers()["content-type"]);
    expect(head.headers()["cache-control"]).toBe("public, max-age=300");
    expect(head.headers()["access-control-allow-origin"]).toBe("*");
  });

  test("step 5: other methods get 405, a tenant key is ignored (C3, C4)", async () => {
    const post = await api.post(DISCOVERY_PATH, { data: {} });
    expect(post.status()).toBe(405);
    const allow = (post.headers()["allow"] ?? "").split(",").map((method) => method.trim());
    expect(allow).toEqual(expect.arrayContaining(["GET", "HEAD"]));

    const anonymous = await api.get(DISCOVERY_PATH);
    const withTenantKey = await api.get(DISCOVERY_PATH, {
      headers: { "x-blocks-key": "00000000000000000000000000000000" },
    });
    expect(withTenantKey.status()).toBe(200);
    expect(await withTenantKey.text()).toBe(await anonymous.text());
  });
});
