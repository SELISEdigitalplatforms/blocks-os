/**
 * Console smoke through the proxy (two Api replicas serve the shell and its API): the launcher and one page per area
 * load with a minted token, without IAM. The token goes where the console keeps its session (the genesis-os
 * `auth-storage` store) and in the host cookie the Api promotes for same-origin calls; IAM itself is stubbed. A smoke, not a feature test:
 * the page stays signed in, the shell renders, no script error, and no call the page makes gets a 401 or a 5xx.
 */
import { expect, test } from "@playwright/test";
import { bases, grant, mintToken, tenantId } from "./support";

const permissions = [
  "blocks-data::schema::get-schema-definitions",
  "blocks-logic::template::read",
  "blocks-monitor::monitor::read",
];

const pages = [
  { name: "launcher", path: "/app/console" },
  { name: "os", path: `/app/${tenantId}/dashboard` },
  { name: "data", path: `/app/${tenantId}/data-gateway` },
  { name: "localization", path: `/app/${tenantId}/services/language` },
  { name: "logic", path: `/app/${tenantId}/workflow` },
  { name: "monitor", path: `/app/${tenantId}/monitor` },
];

test.beforeAll(() => grant(permissions));

for (const { name, path } of pages) {
  test(`${name}: ${path} loads through the proxy with a minted token`, async ({
    page,
    context,
  }) => {
    const token = mintToken("replicas-console", permissions);
    const host = new URL(bases.proxy);
    await context.addCookies([
      { name: host.hostname, value: token, domain: host.hostname, path: "/" },
    ]);
    await context.addInitScript((accessToken) => {
      const state = {
        isAuthenticated: true,
        user: {
          itemId: "replicas-console",
          email: "replicas@example.test",
          firstName: "Replicas",
          lastName: "Console",
        },
        accessToken,
        refreshToken: null,
      };
      window.localStorage.setItem("auth-storage", JSON.stringify({ state, version: 0 }));
    }, token);

    // IAM is not part of the stack: the session calls the console makes to it get a minimal stand-in answer
    // (`auth/me` with the default organization, no impersonation). Anything else sent to IAM is refused.
    await context.route("https://iam.replicas.test/**", (route) => {
      const url = route.request().url();
      if (url.endsWith("/auth/me"))
        return route.fulfill({ json: { org_id: "default", sub: "replicas-console" } });
      if (url.endsWith("/auth/impersonation/status"))
        return route.fulfill({ json: { isImpersonating: false } });
      return route.fulfill({ status: 404, json: {} });
    });

    const pageErrors: string[] = [];
    const serverErrors: string[] = [];
    const trail: string[] = [];
    page.on("pageerror", (error) => pageErrors.push(error.message));
    page.on("requestfailed", (request) => trail.push(`failed ${request.url()}`));
    page.on(
      "framenavigated",
      (frame) => frame === page.mainFrame() && trail.push(`nav ${frame.url()}`),
    );
    page.on("response", (response) => {
      if (
        response.url().startsWith(bases.proxy) &&
        (response.status() >= 500 || response.status() === 401)
      ) {
        serverErrors.push(`${response.status()} ${response.url()}`);
      }
      if (response.status() >= 400) trail.push(`${response.status()} ${response.url()}`);
    });

    const response = await page.goto(`${bases.proxy}${path}`, { waitUntil: "domcontentloaded" });
    expect(response?.status()).toBe(200);
    await page.waitForLoadState("networkidle", { timeout: 30_000 }).catch(() => undefined);

    expect(new URL(page.url()).pathname, `still signed in (${trail.join(", ")})`).not.toMatch(
      /^\/login/,
    );
    await expect(page.locator("#root")).not.toBeEmpty();
    expect(pageErrors, "script errors").toEqual([]);
    expect(serverErrors, "401 or 5xx answers").toEqual([]);
  });
}
