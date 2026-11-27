import fs from "fs";
import path from "path";
import { expect, type Locator, type Page, type Request, type Response } from "@playwright/test";
import { openNamedProjectDashboard } from "./create-and-delete-project";
import { e2eBaseUrl } from "./env";
import { ensureAuthenticated, loginAfterSessionEnded } from "./login-helper";
import { LOCALIZATION_SESSION_PATH, readLocalizationProject } from "./localization-project";
import { openSharedProjectDashboard } from "./suite-helpers";
import { Sidebar } from "./components/sidebar.component";

/**
 * Localization in-app routes (Overview is dashboard; everything else is under /services/).
 *
 * Examples:
 * - Overview → /app/{id}/dashboard
 * - Translations → /app/{id}/services/language
 * - Modules → /app/{id}/services/modules
 */
export type LocalizationRoute =
  | "dashboard"
  | "services/language"
  | "services/modules"
  | "services/glossary"
  | "services/configure"
  | "services/extension-guides";

const ROUTE_NAV_LINK: Record<Exclude<LocalizationRoute, "dashboard">, string> = {
  "services/language": "Translations",
  "services/modules": "Modules",
  "services/glossary": "Glossary",
  "services/configure": "Configuration",
  "services/extension-guides": "Extension Guides",
};

// The glossary list heading is just "Glossary", so it must match exactly (term pages contain it too).
// Drift d7b38645: the dashboard is the unified console's project overview (no "Project Details" heading);
// readyLocator() waits for its "X-Blocks-Key:" label instead.
const ROUTE_HEADING: Record<LocalizationRoute, string | RegExp | null> = {
  dashboard: null,
  "services/language": "Configure keys",
  "services/modules": "Language Modules",
  "services/glossary": /^Glossary$/,
  "services/configure": "Configure Languages",
  "services/extension-guides": "Extension Guides",
};

export function buildProjectRouteUrl(itemId: string, route: string) {
  const normalizedRoute = route.replace(/^\//, "");
  return `${e2eBaseUrl()}/app/${itemId}/${normalizedRoute}`;
}

function readyLocator(page: Page, route: LocalizationRoute) {
  if (route === "dashboard") {
    return page.getByText(/X-Blocks-Key/).first();
  }
  const heading = ROUTE_HEADING[route];
  return heading ? page.getByRole("heading", { name: heading }) : null;
}

export async function persistSuiteSession(page: Page) {
  fs.mkdirSync(path.dirname(LOCALIZATION_SESSION_PATH), { recursive: true });
  await page.context().storageState({ path: LOCALIZATION_SESSION_PATH });
}

type RouteOutcome = "ready" | "session-ended" | "login" | "console" | "timeout";

/** The genesis-os project guard screens that never recover by themselves (see isSessionEndedScreen). */
function sessionEndedHeading(page: Page) {
  return page
    .getByRole("heading", {
      name: /^(Your session has ended|Couldn't return to the console|Couldn't open .+)$/,
    })
    .first();
}

function loginSurfaceMarker(page: Page) {
  return page
    .getByRole("button", { name: "Log in to your account" })
    .or(page.locator("#oidc-email"))
    .first();
}

function consoleMarker(page: Page) {
  return page
    .getByRole("heading", { name: /Your Blocks Projects|Welcome to SELISE Blocks/ })
    .first();
}

/**
 * Waits until the page settles on `ready` or on a screen that needs a recovery. Opening a project route
 * from a saved session first shows the full-page spinner and "Returning to the console…" for up to ~25 s
 * before genesis-os gives up with "Couldn't return to the console" (drift-loc-r4/r5 videos), so a one-shot
 * check right after the navigation misses it; 60 s covers the spinner with margin.
 */
async function waitForRouteOutcome(
  page: Page,
  ready: Locator,
  timeout = 60_000,
): Promise<RouteOutcome> {
  const ended = sessionEndedHeading(page);
  const login = loginSurfaceMarker(page);
  const consoleHeading = consoleMarker(page);
  const settled = await ready
    .or(ended)
    .or(login)
    .or(consoleHeading)
    .first()
    .waitFor({ state: "visible", timeout })
    .then(() => true)
    .catch(() => false);
  if (!settled) return "timeout";
  if (
    await ready
      .first()
      .isVisible()
      .catch(() => false)
  )
    return "ready";
  if (await ended.isVisible().catch(() => false)) return "session-ended";
  if (await login.isVisible().catch(() => false)) return "login";
  return "console";
}

/** Signs in again when needed, reopens the shared project and saves the session for the following tests. */
async function recoverSuiteSession(page: Page, outcome: RouteOutcome) {
  const fixture = readLocalizationProject();
  if (!fixture?.projectName) throw new Error("Missing fixtures/localization-project.json");
  if (outcome === "session-ended" || outcome === "timeout") {
    await loginAfterSessionEnded(page);
  } else if (outcome === "login") {
    await ensureAuthenticated(page);
  }
  await openNamedProjectDashboard(page, fixture.projectName, {
    dashboardUrl: fixture.dashboardUrl || buildProjectRouteUrl(fixture.itemId, "dashboard"),
  });
  await persistSuiteSession(page);
}

/** The ready marker of a route; unknown routes fall back to the side nav's Localization group. */
function routeReady(page: Page, route: LocalizationRoute) {
  return readyLocator(page, route) ?? new Sidebar(page).localizationGroup;
}

/**
 * Makes sure the test's page holds a usable session on the shared project before the test starts: opens
 * the dashboard and, when it ends on a guard, login or console screen, signs in again and reopens the
 * project. A context built from the saved storage state alone often ended on "Couldn't return to the
 * console" at its first project route (drift-loc-r2/r4/r5, full-after-localization), which broke tests
 * that arm a 30 s request wait before opening a page.
 */
export async function ensureSuiteSessionUsable(page: Page) {
  const fixture = readLocalizationProject();
  if (!fixture?.itemId) return; // localization-setup has not run
  await page.goto(buildProjectRouteUrl(fixture.itemId, "dashboard"), {
    waitUntil: "domcontentloaded",
  });
  const outcome = await waitForRouteOutcome(page, routeReady(page, "dashboard"));
  if (outcome === "ready") return;
  await recoverSuiteSession(page, outcome);
  await expect(routeReady(page, "dashboard")).toBeVisible({ timeout: 30_000 });
}

/**
 * Open a localization project route via direct URL.
 *
 * Happy path: `goto(/app/{itemId}/dashboard)` or `goto(/app/{itemId}/services/...)`.
 * Recovery: guard, login or console screen -> sign in again if needed, reopen the shared project from the
 * console, then open the route through the side nav (or the URL for the dashboard).
 */
export async function openProjectRoute(
  page: Page,
  route: LocalizationRoute | string = "dashboard",
) {
  const fixture = readLocalizationProject();
  if (!fixture?.itemId) {
    throw new Error(
      "Missing fixtures/localization-project.json — run localization-setup first (suite.setup.spec.ts).",
    );
  }

  const normalizedRoute = route.replace(/^\//, "") as LocalizationRoute;
  const targetUrl = buildProjectRouteUrl(fixture.itemId, normalizedRoute);
  const ready = routeReady(page, normalizedRoute);

  await page.goto(targetUrl, { waitUntil: "domcontentloaded" });
  const outcome = await waitForRouteOutcome(page, ready);
  if (outcome === "ready") {
    await persistSuiteSession(page);
    return { projectName: fixture.projectName };
  }

  await recoverSuiteSession(page, outcome);

  const navLink =
    normalizedRoute !== "dashboard"
      ? ROUTE_NAV_LINK[normalizedRoute as Exclude<LocalizationRoute, "dashboard">]
      : undefined;

  if (navLink) {
    // Drift d7b38645: the Localization links sit in the side nav's collapsed "Localization" group.
    const sidebar = new Sidebar(page);
    await sidebar.revealLocalizationLinks();
    await sidebar.navigation.getByRole("link", { name: navLink, exact: true }).click();
  } else {
    await page.goto(targetUrl, { waitUntil: "domcontentloaded" });
  }

  await expect(ready).toBeVisible({ timeout: 30_000 });
  await persistSuiteSession(page);
  return { projectName: fixture.projectName };
}

export async function openLocalizationConsole(page: Page) {
  await ensureAuthenticated(page);
  await expect(
    page.getByRole("heading", { name: /Your Blocks Projects|Welcome to SELISE Blocks/ }),
  ).toBeVisible({ timeout: 30_000 });
}

export async function openLocalizationDashboard(page: Page) {
  await openSharedProjectDashboard(page);
}

export async function openProjectDashboard(page: Page) {
  return openProjectRoute(page, "dashboard");
}

export async function openTranslations(page: Page) {
  return openProjectRoute(page, "services/language");
}

export async function openModules(page: Page) {
  return openProjectRoute(page, "services/modules");
}

export async function openGlossary(page: Page) {
  return openProjectRoute(page, "services/glossary");
}

export async function openConfiguration(page: Page) {
  return openProjectRoute(page, "services/configure");
}

export async function openExtensionGuides(page: Page) {
  return openProjectRoute(page, "services/extension-guides");
}

export async function openNewKey(page: Page) {
  return openProjectRoute(page, "services/language/translations/new-key");
}

export async function openLogs(page: Page) {
  return openProjectRoute(page, "services/language/logs");
}

/**
 * Runs `open` (a page opener such as openTranslations) and returns the last request matching `predicate`
 * that the page sent meanwhile, waiting up to `timeout` after `open` returns for one to arrive. Unlike a
 * waitForRequest armed before the opener, the time openProjectRoute spends recovering a session (sign in
 * again, reopen the project) does not count against the wait, and a request sent by the page before the
 * recovery is replaced by the one the recovered page sends.
 */
export async function lastRequestWhile(
  page: Page,
  predicate: (request: Request) => boolean,
  open: () => Promise<unknown>,
  timeout = 30_000,
): Promise<Request> {
  let last: Request | undefined;
  const onRequest = (request: Request) => {
    if (predicate(request)) last = request;
  };
  page.on("request", onRequest);
  try {
    await open();
    await expect.poll(() => last !== undefined, { timeout }).toBe(true);
    return last as Request;
  } finally {
    page.off("request", onRequest);
  }
}

/** Like lastRequestWhile, for responses. */
export async function lastResponseWhile(
  page: Page,
  predicate: (response: Response) => boolean,
  open: () => Promise<unknown>,
  timeout = 30_000,
): Promise<Response> {
  let last: Response | undefined;
  const onResponse = (response: Response) => {
    if (predicate(response)) last = response;
  };
  page.on("response", onResponse);
  try {
    await open();
    await expect.poll(() => last !== undefined, { timeout }).toBe(true);
    return last as Response;
  } finally {
    page.off("response", onResponse);
  }
}
