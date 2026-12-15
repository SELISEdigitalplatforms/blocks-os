import { expect, type Page, type Route } from "@playwright/test";
import { test } from "../../../support/test-base";
import { ensureAuthenticated, isLoginSurface } from "../../../support/login-helper";
import { waitForOsDashboardReady } from "../../../support/create-and-delete-project";
import { buildProjectRouteUrl, gotoE2e } from "../../../support/navigation";
import { OS_SESSION_PATH, osSessionExists, readOsProject } from "../../../support/os-project";
import {
  bannersApi,
  captureOsApiHeaders,
  pageApi,
  type ApiHeaders,
  type BannerBody,
  type BannerRow,
} from "../../pages/platform-admin/banners";

/**
 * Platform banners, phase 2: the banner stack users see at the top of the OS console.
 *
 * Part A answers GetActive with fixed data through page.route, so it needs no platform admin and does not depend on
 * the banners that exist on dev. Part B uses real banners: it needs a root-project platform admin holding
 * `blocks-os::platform-admin::manage-banners` and is skipped unless E2E_PLATFORM_ADMIN_ROOT_ITEM_ID is set.
 * Every test runs in a fresh browser context, so localStorage starts without banner records.
 */
const rootItemId = process.env.E2E_PLATFORM_ADMIN_ROOT_ITEM_ID?.trim();

const GET_ACTIVE = "**/api/os/PlatformBanners/GetActive**";

type Details = { linkText: string; title: string; content: string; autoOpen: boolean };
type Banner = {
  id: string;
  version: number;
  type: "Info" | "Warning" | "Critical" | "Success";
  message: string;
  isClosable: boolean;
  details: Details | null;
};

const A1_MESSAGE = "We are updating roles and permissions today. You may need to update yours.";
const A1_TITLE = "We are updating roles and permissions";

/** The spec's §6.1 answer. */
const a1 = (version = 3): Banner => ({
  id: "a1",
  version,
  type: "Warning",
  message: A1_MESSAGE,
  isClosable: true,
  details: {
    linkText: "",
    title: A1_TITLE,
    content: "Today, **10 December, 09:00–18:00**, some roles and permissions change.",
    autoOpen: false,
  },
});
const b2: Banner = {
  id: "b2",
  version: 1,
  type: "Success",
  message: "Year-end release: see what is new in Blocks OS and Studio.",
  isClosable: false,
  details: null,
};

const info = (id: string, overrides: Partial<Banner> = {}): Banner => ({
  id,
  version: 1,
  type: "Info",
  message: `E2E banner ${id}`,
  isClosable: true,
  details: null,
  ...overrides,
});

function sharedProject() {
  const project = readOsProject();
  if (!project) throw new Error("fixtures/os-project.json is missing: run os-setup first.");
  return project;
}

/** Answers every GetActive call with `banners()` (read at call time, so a test can change the answer). */
async function answerGetActive(page: Page, banners: () => Banner[]) {
  const requests: URL[] = [];
  await page.route(GET_ACTIVE, async (route: Route) => {
    requests.push(new URL(route.request().url()));
    await route.fulfill({ json: { isSuccess: true, banners: banners() } });
  });
  return requests;
}

/**
 * Opens the shared project's dashboard and stays there. `ensureAuthenticated` runs only on the sign-in page: it
 * always loads the console, and when the console is still painting it also goes through /login, so the tests used to
 * run on the project list after three page loads, each asking GetActive once and the first using up the window that
 * opens by itself. When more than one page load was needed (signing in again, or the dashboard reloading itself),
 * the banner records and `requests` are cleared and the dashboard is loaded once more, so each test starts from one
 * clean page load. The session file is not rewritten, so no banner record reaches another test's context.
 */
async function openDashboard(page: Page, requests?: URL[]) {
  let loads = 0;
  const countLoad = () => {
    loads += 1;
  };
  page.on("load", countLoad);
  try {
    const dashboard = buildProjectRouteUrl(sharedProject().itemId, "dashboard");
    await gotoE2e(page, dashboard);
    if (await isLoginSurface(page)) {
      await ensureAuthenticated(page);
      await gotoE2e(page, dashboard);
    }
    await waitForSharedDashboard(page);
  } finally {
    page.off("load", countLoad);
  }
  if (loads <= 1) return;
  await page.evaluate(() => {
    for (const key of Object.keys(localStorage)) {
      if (key.startsWith("platform-banner:")) localStorage.removeItem(key);
    }
  });
  if (requests) requests.length = 0;
  await reloadDashboard(page);
}

/** Reloads the dashboard and waits until it is the dashboard again, not the console. */
async function reloadDashboard(page: Page) {
  await page.reload({ waitUntil: "domcontentloaded" });
  await waitForSharedDashboard(page);
}

/**
 * The shared project's dashboard has painted. Matched on the URL, not the project name: at 375 px the name is only
 * in the collapsed sidebar's hidden tooltip.
 */
async function waitForSharedDashboard(page: Page) {
  await waitForOsDashboardReady(page);
  await expect(page).toHaveURL(new RegExp(`/app/${sharedProject().itemId}/dashboard`));
}

const notices = (page: Page) => page.getByRole("region", { name: "Notices" });
const strips = (page: Page) => notices(page).locator("[data-banner-type]");
const errorToasts = (page: Page) => page.locator("li.destructive");

async function expectNoMergeAnnouncement(page: Page) {
  await expect(page.getByTestId("merge-announcement-banner")).toHaveCount(0);
}

test.describe("Platform banners display — fixed answers", () => {
  test("shows the banners in order above the console header, with their roles (H1, H2, H9, C13)", async ({
    page,
  }) => {
    const requests = await answerGetActive(page, () => [a1(), b2]);
    await openDashboard(page, requests);

    await expect(strips(page)).toHaveCount(2, { timeout: 30_000 });
    expect(requests[0].searchParams.get("service")).toBe("blocks-os");
    await expect(strips(page).nth(0)).toHaveAttribute("data-banner-type", "Warning");
    await expect(strips(page).nth(1)).toHaveAttribute("data-banner-type", "Success");

    const warning = notices(page).getByRole("alert");
    await expect(warning).toContainText(A1_MESSAGE);
    await expect(warning.getByRole("button", { name: "Learn more" })).toBeVisible();
    await expect(warning.getByRole("button", { name: "Close this notice" })).toBeVisible();
    const success = notices(page).getByRole("status");
    await expect(success).toContainText(b2.message);
    await expect(success.getByRole("button")).toHaveCount(0);

    await expect(page.locator("html")).toHaveAttribute("data-platform-banners", "");
    const stack = await notices(page).boundingBox();
    // The dashboard's own header (genesis-os DashboardHeader), below the stack in the page flow.
    const header = await page.locator("header").first().boundingBox();
    expect(stack && header, "the stack and the page header are on screen").toBeTruthy();
    expect(header!.y).toBeGreaterThanOrEqual(stack!.y + stack!.height - 1);
    await expectNoMergeAnnouncement(page);
  });

  test("opens the details window from Learn more and returns focus when it closes (H3, C13)", async ({
    page,
  }) => {
    await answerGetActive(page, () => [a1(), b2]);
    await openDashboard(page);
    const link = notices(page).getByRole("button", { name: "Learn more" });

    await link.click({ timeout: 30_000 });
    const dialog = page.getByRole("dialog", { name: A1_TITLE });
    await expect(dialog).toBeVisible();
    await expect(dialog.locator("strong", { hasText: "10 December, 09:00–18:00" })).toBeVisible();
    await expect(dialog.getByRole("button", { name: "Close" }).last()).toBeVisible();

    await page.keyboard.press("Escape");
    await expect(dialog).toBeHidden();
    await expect(link).toBeFocused();
  });

  test("keeps a closed banner closed until its version changes (H4, H5)", async ({ page }) => {
    let version = 3;
    await answerGetActive(page, () => [a1(version), b2]);
    await openDashboard(page);

    await notices(page)
      .getByRole("button", { name: "Close this notice" })
      .click({ timeout: 30_000 });
    await expect(page.getByText(A1_MESSAGE)).toHaveCount(0);
    await expect(strips(page)).toHaveCount(1);

    await page.reload();
    await expect(page.getByText(b2.message)).toBeVisible({ timeout: 30_000 });
    await expect(page.getByText(A1_MESSAGE)).toHaveCount(0);

    version = 4;
    await page.reload();
    await expect(page.getByText(A1_MESSAGE)).toBeVisible({ timeout: 30_000 });
  });

  test("opens a window by itself once per version, with safe content (H6, C10)", async ({
    page,
  }) => {
    let version = 2;
    const c3 = () =>
      info("c3", {
        version,
        details: {
          linkText: "",
          title: "E2E auto window",
          content:
            "### What to do\n\n1. Read the [link](https://example.com)\n2. <b>x</b>\n\n> [!NOTE]\n> Note text",
          autoOpen: true,
        },
      });
    await answerGetActive(page, () => [c3()]);
    await openDashboard(page);

    const dialog = page.getByRole("dialog", { name: "E2E auto window" });
    await expect(dialog).toBeVisible({ timeout: 30_000 });
    await expect(dialog.getByRole("link", { name: "link" })).toHaveAttribute("target", "_blank");
    await expect(dialog.getByText("<b>x</b>")).toBeVisible();
    await expect(dialog.locator("b")).toHaveCount(0);
    await expect(dialog.getByText("Note", { exact: true })).toBeVisible();
    await expect(dialog.getByText("Note text")).toBeVisible();

    await page.keyboard.press("Escape");
    await expect(dialog).toBeHidden();
    await page.reload();
    await expect(strips(page)).toHaveCount(1, { timeout: 30_000 });
    await expect(page.getByRole("dialog")).toHaveCount(0);

    version = 3;
    await page.reload();
    await expect(dialog).toBeVisible({ timeout: 30_000 });
  });

  test("opens windows by themselves one at a time, in order (H6, C9)", async ({ page }) => {
    const auto = (id: string) =>
      info(id, { details: { linkText: "", title: `Window ${id}`, content: id, autoOpen: true } });
    await answerGetActive(page, () => [auto("d4"), auto("e5")]);
    await openDashboard(page);

    await expect(page.getByRole("dialog", { name: "Window d4" })).toBeVisible({ timeout: 30_000 });
    await expect(page.getByRole("dialog")).toHaveCount(1);
    await page.keyboard.press("Escape");
    await expect(page.getByRole("dialog", { name: "Window e5" })).toBeVisible();
    await expect(page.getByRole("dialog")).toHaveCount(1);
  });

  test("shows at most 3 banners (E9)", async ({ page }) => {
    await answerGetActive(page, () => ["f1", "f2", "f3", "f4"].map((id) => info(id)));
    await openDashboard(page);

    await expect(strips(page)).toHaveCount(3, { timeout: 30_000 });
    await expect(page.getByText("E2E banner f4")).toHaveCount(0);
  });

  test("a failed or slow GetActive never breaks or holds up the dashboard (C2, C3, C14)", async ({
    page,
  }) => {
    test.setTimeout(120_000);
    await page.route(GET_ACTIVE, (route) => route.abort("failed"));
    await openDashboard(page);
    await expect(page.locator("a[href*='/app/']").first()).toBeVisible({ timeout: 30_000 });
    await expect(notices(page)).toHaveCount(0);
    await expect(errorToasts(page)).toHaveCount(0);

    await page.unroute(GET_ACTIVE);
    let answered = 0;
    await page.route(GET_ACTIVE, async (route) => {
      await new Promise((resolve) => setTimeout(resolve, 6_000));
      answered += 1;
      await route
        .fulfill({ json: { isSuccess: true, banners: [info("slow")] } })
        .catch(() => undefined);
    });
    await page.reload();
    await expect(page.locator("a[href*='/app/']").first()).toBeVisible({ timeout: 30_000 });
    expect(answered, "the dashboard is usable before the slow answer comes").toBe(0);
    await page.waitForTimeout(8_000);
    await expect(page.getByText("E2E banner slow")).toHaveCount(0);
    await expect(notices(page)).toHaveCount(0);
    await expect(errorToasts(page)).toHaveCount(0);
  });

  test("renders no stack and no layout attribute for an empty answer (C5)", async ({ page }) => {
    const requests = await answerGetActive(page, () => []);
    await openDashboard(page, requests);

    await expect.poll(() => requests.length, { timeout: 30_000 }).toBeGreaterThan(0);
    await expect(page.locator("a[href*='/app/']").first()).toBeVisible({ timeout: 30_000 });
    await expect(notices(page)).toHaveCount(0);
    await expect(page.locator("html")).not.toHaveAttribute("data-platform-banners");
  });

  test("asks once on load, again on focus after a minute, not on in-app navigation (H1, H7, C4, H10)", async ({
    page,
  }) => {
    test.setTimeout(180_000);
    const requests = await answerGetActive(page, () => [a1(), b2]);
    await openDashboard(page, requests);
    await expect(strips(page)).toHaveCount(2, { timeout: 30_000 });
    const firstLoad = requests.length;
    expect(firstLoad).toBe(1);

    await page.waitForTimeout(65_000);
    expect(requests.length).toBe(1);

    await page.evaluate(() =>
      document.dispatchEvent(new Event("visibilitychange", { bubbles: true })),
    );
    await expect.poll(() => requests.length, { timeout: 15_000 }).toBe(2);

    const before = page.url();
    const link = page
      .locator(`a[href*='/app/${sharedProject().itemId}/']:not([href$='/dashboard'])`)
      .first();
    await link.click({ timeout: 30_000 });
    await expect.poll(() => page.url(), { timeout: 30_000 }).not.toBe(before);
    await page.waitForTimeout(3_000);
    expect(requests.length).toBe(2);
    await expect(strips(page)).toHaveCount(2);
    await expectNoMergeAnnouncement(page);
  });

  test.describe("at 375 px", () => {
    test("wraps the message in full and keeps a 44 × 44 px close button (H13)", async ({
      page,
    }) => {
      // Narrowed in the test, not with test.use: the suite's session refresh fixture runs before the test and
      // waits for the project name, which at 375 px is only in the collapsed sidebar's hidden tooltip.
      await page.setViewportSize({ width: 375, height: 800 });
      await answerGetActive(page, () => [a1(), b2]);
      await openDashboard(page);

      const message = notices(page).getByText(A1_MESSAGE);
      await expect(message).toBeVisible({ timeout: 30_000 });
      const clipped = await message.evaluate((el) => {
        const box = el.parentElement!;
        return (
          box.scrollWidth > box.clientWidth + 1 || getComputedStyle(box).textOverflow === "ellipsis"
        );
      });
      expect(clipped).toBe(false);

      const close = await notices(page)
        .getByRole("button", { name: "Close this notice" })
        .boundingBox();
      expect(close!.width).toBeGreaterThanOrEqual(44);
      expect(close!.height).toBeGreaterThanOrEqual(44);
    });
  });
});

test.describe("Platform banners display — real banners", () => {
  test.skip(
    !rootItemId,
    "E2E_PLATFORM_ADMIN_ROOT_ITEM_ID is not set (needs a root-project platform admin with manage-banners)",
  );
  test.describe.configure({ mode: "serial" });

  const pad = (n: number) => String(n).padStart(2, "0");
  const now = new Date();
  const runId = `${now.getUTCFullYear()}${pad(now.getUTCMonth() + 1)}${pad(now.getUTCDate())}${pad(now.getUTCHours())}${pad(now.getUTCMinutes())}${pad(now.getUTCSeconds())}`;
  const bannerName = `E2E display ${runId}`;
  const MESSAGE = "E2E display banner, please ignore.";
  const EDITED = "E2E display banner (edited), please ignore.";
  const TITLE = "E2E display details";

  let headers: ApiHeaders;
  let bannerId = "";
  let skipDisplay = "";

  const body = (message: string, id: string | null = null, version: number | null = null) => ({
    id,
    version,
    name: bannerName,
    message,
    type: "Info",
    isClosable: true,
    allApps: false,
    apps: ["blocks-os"],
    startsAt: null,
    endsAt: new Date(Date.now() + 15 * 60_000).toISOString().replace(/\.\d{3}Z$/, "Z"),
    isEnabled: true,
    details: { linkText: "", title: TITLE, content: "**Bold**", autoOpen: true },
  });

  async function openRoot(page: Page) {
    headers = await captureOsApiHeaders(page, async () => {
      await gotoE2e(page, buildProjectRouteUrl(rootItemId!, "dashboard"));
      await ensureAuthenticated(page);
    });
  }

  /** Reloads the dashboard every 10 seconds, for up to 60 seconds (the server's cache), until `check` passes. */
  async function reloadUntil(page: Page, check: () => Promise<boolean>) {
    for (let i = 0; i < 7; i++) {
      if (await check()) return true;
      await page.waitForTimeout(10_000);
      await reloadDashboard(page);
    }
    return check();
  }

  test.afterAll(async ({ browser }) => {
    if (!headers) return;
    const context = await browser.newContext({
      ...(osSessionExists() ? { storageState: OS_SESSION_PATH } : {}),
    });
    const page = await context.newPage();
    try {
      await gotoE2e(page, buildProjectRouteUrl(rootItemId!, "dashboard"));
      await ensureAuthenticated(page);
      const list = await pageApi<{ banners: BannerRow[] }>(page, headers, "GET", bannersApi.list);
      for (const banner of list.json.banners ?? []) {
        if (banner.name === bannerName) {
          await pageApi(page, headers, "DELETE", bannersApi.remove(banner.id));
        }
      }
    } finally {
      await context.close();
    }
  });

  test("a live banner shows and opens its window once by itself (H1, H6)", async ({ page }) => {
    test.setTimeout(180_000);
    await openRoot(page);
    const saved = await pageApi<{ banner: BannerBody }>(
      page,
      headers,
      "POST",
      bannersApi.save,
      body(MESSAGE),
    );
    expect(saved.status).toBe(200);
    bannerId = saved.json.banner.id;

    await openDashboard(page);
    const shown = await reloadUntil(page, async () => (await page.getByText(MESSAGE).count()) > 0);
    if (!shown) {
      const active = await pageApi<{ banners: { id: string }[] }>(
        page,
        headers,
        "GET",
        bannersApi.active("blocks-os"),
      );
      if (active.json.banners.length >= 3 && !active.json.banners.some((b) => b.id === bannerId)) {
        skipDisplay = "three live Blocks OS banners rank above the test banner";
        test.info().annotations.push({ type: "skipped steps", description: skipDisplay });
        return;
      }
    }
    expect(shown, "the banner shows within 60 seconds").toBe(true);

    const dialog = page.getByRole("dialog", { name: TITLE });
    await expect(dialog).toBeVisible({ timeout: 30_000 });
    await page.keyboard.press("Escape");
    await expect(dialog).toBeHidden();
    await page.reload();
    await expect(page.getByText(MESSAGE)).toBeVisible({ timeout: 30_000 });
    await expect(page.getByRole("dialog")).toHaveCount(0);
  });

  test("a closed banner stays closed until an admin edits it (H4, H5)", async ({ page }) => {
    test.setTimeout(180_000);
    test.skip(!bannerId, "the banner was not created");
    test.skip(Boolean(skipDisplay), skipDisplay);
    await openRoot(page);
    await openDashboard(page);
    const strip = notices(page).locator("[data-banner-type]", { hasText: MESSAGE });
    await expect(strip).toBeVisible({ timeout: 60_000 });
    // A fresh context: the window opens by itself once more; close it first.
    const dialog = page.getByRole("dialog", { name: TITLE });
    if (await dialog.isVisible({ timeout: 5_000 }).catch(() => false)) {
      await page.keyboard.press("Escape");
      await expect(dialog).toBeHidden();
    }
    await strip.getByRole("button", { name: "Close this notice" }).click();
    await expect(page.getByText(MESSAGE)).toHaveCount(0);
    await page.reload();
    await expect(page.locator("a[href*='/app/']").first()).toBeVisible({ timeout: 30_000 });
    await expect(page.getByText(MESSAGE)).toHaveCount(0);

    const current = await pageApi<{ banner: BannerBody }>(
      page,
      headers,
      "GET",
      bannersApi.get(bannerId),
    );
    const edited = await pageApi(
      page,
      headers,
      "POST",
      bannersApi.save,
      body(EDITED, bannerId, current.json.banner.version),
    );
    expect(edited.status).toBe(200);
    expect(
      await reloadUntil(page, async () => (await page.getByText(EDITED).count()) > 0),
      "the edited banner shows again within 60 seconds",
    ).toBe(true);
  });

  test("a deleted banner goes away (H8)", async ({ page }) => {
    test.setTimeout(180_000);
    test.skip(!bannerId, "the banner was not created");
    await openRoot(page);
    const removed = await pageApi(page, headers, "DELETE", bannersApi.remove(bannerId));
    expect(removed.status).toBe(200);
    if (skipDisplay) return;

    await openDashboard(page);
    expect(
      await reloadUntil(
        page,
        async () =>
          (await page.getByText(EDITED).count()) === 0 &&
          (await page.getByText(MESSAGE).count()) === 0,
      ),
      "the banner is gone within 60 seconds",
    ).toBe(true);
  });
});
