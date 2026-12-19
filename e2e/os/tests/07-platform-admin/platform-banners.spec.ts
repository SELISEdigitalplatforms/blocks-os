import { expect, type Page } from "@playwright/test";
import { test } from "../../../support/test-base";
import { ensureAuthenticated } from "../../../support/login-helper";
import { buildProjectRouteUrl, gotoE2e } from "../../../support/navigation";
import { OS_SESSION_PATH, osSessionExists, readOsProject } from "../../../support/os-project";
import {
  BannerEditorPage,
  BannersListPage,
  bannersApi,
  captureOsApiHeaders,
  p95,
  pageApi,
  type ActiveBanner,
  type ApiHeaders,
  type BannerBody,
  type BannerRow,
} from "../../pages/platform-admin/banners";

/**
 * Platform banners, phase 1: the live-banner Api every signed-in user may call, and the platform admin's
 * list and editor. Part A runs with the suite's ordinary account. Part B needs a root-project platform admin
 * holding `blocks-os::platform-admin::manage-banners`, which the shared accounts are not: it is skipped
 * unless E2E_PLATFORM_ADMIN_ROOT_ITEM_ID (the root environment's item id) is set.
 */
const rootItemId = process.env.E2E_PLATFORM_ADMIN_ROOT_ITEM_ID?.trim();

const pad = (n: number) => String(n).padStart(2, "0");
const now = new Date();
const runId = `${now.getUTCFullYear()}${pad(now.getUTCMonth() + 1)}${pad(now.getUTCDate())}${pad(now.getUTCHours())}${pad(now.getUTCMinutes())}${pad(now.getUTCSeconds())}`;
const bannerName = `E2E banner ${runId}`;
const perfPrefix = `E2E perf ${runId}`;

/** Part B's browser runs at UTC+6 (no daylight saving), so picked times are not UTC (E10). */
const BROWSER_TIME_ZONE = "Asia/Dhaka";
const BROWSER_OFFSET_HOURS = 6;

/**
 * Budgets from this E2E runner against dev (#407 Q1: B, 2026-12-15). The spec's 300 / 800 ms (§5, H16)
 * fit a runner close to dev; this runner's own round trip to dev is about 370 ms per call.
 */
const ACTIVE_P95_MS = 700;
const ADMIN_P95_MS = 1200;

const FORBIDDEN_ACTIVE_FIELDS = ["name", "apps", "startsAt", "endsAt", "isEnabled", "order"];
const BANNER_TYPES = ["Info", "Warning", "Critical", "Success"];

function sharedProject() {
  const project = readOsProject();
  if (!project) throw new Error("fixtures/os-project.json is missing: run os-setup first.");
  return project;
}

async function openEnvironment(page: Page, itemId: string, route = "dashboard") {
  // The console's own `Me` call is only the signal that the page is ready. Its body is read by a fresh
  // call: the intercepted response's body is gone once the console navigates on after it (post-merge
  // E2E, 2026-12-15: "No resource with given identifier found").
  const loaded = page.waitForResponse(
    (r) => r.url().includes("/api/os/PlatformAdmin/Me") && r.status() === 200,
    { timeout: 60_000 },
  );
  const headers = await captureOsApiHeaders(page, async () => {
    await gotoE2e(page, buildProjectRouteUrl(itemId, route));
    await ensureAuthenticated(page);
  });
  await loaded;
  const me = await pageApi<{ isPlatformAdmin: boolean; canManageBanners?: boolean }>(
    page,
    headers,
    "GET",
    "/api/os/PlatformAdmin/Me",
  );
  expect(me.status, "PlatformAdmin/Me").toBe(200);
  return { headers, me: me.json };
}

const logTimes = (label: string, times: number[]) => {
  const value = p95(times);
  console.log(
    `${label}: ${times.map((ms) => ms.toFixed(0)).join(", ")} ms; p95 ${value.toFixed(0)} ms`,
  );
  return value;
};

test.describe("Platform banners — signed-in user", () => {
  test.describe.configure({ mode: "serial" });

  let headers: ApiHeaders;

  test("GetActive answers any signed-in user with only what the strip needs", async ({ page }) => {
    const project = sharedProject();
    ({ headers } = await openEnvironment(page, project.itemId));

    const active = await pageApi<{ isSuccess: boolean; banners: ActiveBanner[] }>(
      page,
      headers,
      "GET",
      bannersApi.active("blocks-os"),
    );
    expect(active.status).toBe(200);
    expect(active.json.isSuccess).toBe(true);
    expect(active.json.banners.length).toBeLessThanOrEqual(3);
    for (const banner of active.json.banners) {
      expect(banner.id).toBeTruthy();
      expect(typeof banner.version).toBe("number");
      expect(BANNER_TYPES).toContain(banner.type);
      expect(banner.message.length).toBeGreaterThan(0);
      expect(banner.message.length).toBeLessThanOrEqual(280);
      expect(typeof banner.isClosable).toBe("boolean");
      for (const field of FORBIDDEN_ACTIVE_FIELDS) expect(banner).not.toHaveProperty(field);
    }

    for (const path of [bannersApi.active(), bannersApi.active("blocks-data")]) {
      const refused = await pageApi<{ errors?: Record<string, unknown> }>(
        page,
        headers,
        "GET",
        path,
      );
      expect(refused.status, path).toBe(400);
      expect(refused.json.errors).toHaveProperty("Service");
    }
  });

  test("GetActive needs a signed-in caller", async ({ page, playwright }) => {
    const project = sharedProject();
    await openEnvironment(page, project.itemId);
    const anonymous = await playwright.request.newContext({ baseURL: new URL(page.url()).origin });
    try {
      const response = await anonymous.get(bannersApi.active("blocks-os"));
      expect(response.status()).toBe(401);
    } finally {
      await anonymous.dispose();
    }
  });

  test("an ordinary user cannot reach the admin Api, menu or pages", async ({ page }) => {
    const project = sharedProject();
    const opened = await openEnvironment(page, project.itemId);
    headers = opened.headers;
    expect(opened.me.canManageBanners ?? false).toBe(false);

    const list = await pageApi(page, headers, "GET", bannersApi.list);
    expect(list.status).toBe(403);

    await expect(page.getByText("Banners", { exact: true })).toHaveCount(0);
    await gotoE2e(page, buildProjectRouteUrl(project.itemId, "platform-admin/banners"));
    await expect(page).toHaveURL(new RegExp(`/app/${project.itemId}/dashboard`), {
      timeout: 30_000,
    });
  });

  test(`GetActive stays fast (p95 ≤ ${ACTIVE_P95_MS} ms over 100 calls)`, async ({ page }) => {
    test.setTimeout(180_000);
    const project = sharedProject();
    ({ headers } = await openEnvironment(page, project.itemId));

    await pageApi(page, headers, "GET", bannersApi.active("blocks-os"));
    const times: number[] = [];
    for (let i = 0; i < 100; i++) {
      const call = await pageApi(page, headers, "GET", bannersApi.active("blocks-os"));
      expect(call.status).toBe(200);
      times.push(call.ms);
    }
    expect(logTimes("GetActive", times)).toBeLessThanOrEqual(ACTIVE_P95_MS);
  });
});

test.describe("Platform banners — platform admin", () => {
  test.skip(
    !rootItemId,
    "E2E_PLATFORM_ADMIN_ROOT_ITEM_ID is not set (needs a root-project platform admin with manage-banners)",
  );
  test.describe.configure({ mode: "serial" });
  test.use({ timezoneId: BROWSER_TIME_ZONE });

  let headers: ApiHeaders;
  let bannerId = "";

  const listBanners = async (page: Page) => {
    const list = await pageApi<{ totalCount: number; banners: BannerRow[] }>(
      page,
      headers,
      "GET",
      bannersApi.list,
    );
    expect(list.status).toBe(200);
    return list;
  };

  const getBanner = async (page: Page, id: string) =>
    pageApi<{ banner: BannerBody }>(page, headers, "GET", bannersApi.get(id));

  // Deletes whatever this run created, also after a failure half-way (the live banner ends by itself 15 minutes
  // after creation, and perf banners are off). A fresh context with the suite's session and the captured headers.
  test.afterAll(async ({ browser }) => {
    if (!headers) return;
    const context = await browser.newContext({
      ...(osSessionExists() ? { storageState: OS_SESSION_PATH } : {}),
    });
    const page = await context.newPage();
    try {
      await gotoE2e(page, buildProjectRouteUrl(rootItemId!, "dashboard"));
      await ensureAuthenticated(page);
      const list = await listBanners(page);
      for (const banner of list.json.banners) {
        if (banner.name === bannerName || banner.name.startsWith(perfPrefix)) {
          await pageApi(page, headers, "DELETE", bannersApi.remove(banner.id));
        }
      }
    } finally {
      await context.close();
    }
  });

  test("the root project offers Banners to a platform admin with manage-banners", async ({
    page,
  }) => {
    const opened = await openEnvironment(page, rootItemId!);
    headers = opened.headers;
    expect(opened.me).toMatchObject({ isPlatformAdmin: true, canManageBanners: true });

    await page.getByText("Platform Admin", { exact: true }).first().click();
    await page.getByText("Banners", { exact: true }).first().click();
    const list = new BannersListPage(page);
    await expect(page).toHaveURL(/\/platform-admin\/banners$/, { timeout: 30_000 });
    await expect(list.heading()).toBeVisible({ timeout: 30_000 });
    await expect(page.getByText("Showing now", { exact: true })).toBeVisible();
    for (const app of ["Blocks OS", "IAM", "Agents", "Release", "Utilities", "Studio"]) {
      await expect(page.getByText(app, { exact: true }).first()).toBeVisible();
    }
    for (const label of ["All", "Live now", "Scheduled", "Ended", "Off"]) {
      await expect(list.filter(label)).toBeVisible();
    }
  });

  test("creates a live banner with a details window that only Blocks OS gets", async ({ page }) => {
    test.setTimeout(180_000);
    await openEnvironment(page, rootItemId!, "platform-admin/banners/new");
    const editor = new BannerEditorPage(page);
    await expect(page.getByRole("heading", { name: "New banner" })).toBeVisible({
      timeout: 30_000,
    });

    // Defaults (H3).
    await expect(editor.radio(/^Info/)).toBeChecked();
    await expect(editor.switchFor("Users can close it")).toBeChecked();
    await expect(editor.checkbox("All apps")).toBeChecked();
    await expect(editor.radio("As soon as it is turned on")).toBeChecked();
    await expect(editor.radio("No end date: it shows until you turn it off")).toBeChecked();
    await expect(editor.switchFor(/^Details window/)).not.toBeChecked();
    await expect(editor.switchFor("Show to users")).not.toBeChecked();

    // Nothing saves without a name and a message (C4).
    let saves = 0;
    page.on("request", (req) => {
      if (req.url().includes(bannersApi.save)) saves += 1;
    });
    await editor.save();
    await expect(page.getByText("Fix the fields marked in red, then save again.")).toBeVisible();
    await expect(page.getByText("Give the banner a name.")).toBeVisible();
    await expect(page.getByText("Enter a message.")).toBeVisible();
    expect(saves).toBe(0);

    await editor.field("Name").fill(bannerName);
    await editor.field("Message").fill("E2E test banner, please ignore.");
    await editor.checkbox("All apps").click();
    await editor.checkbox("Blocks OS").click();

    // Until now + 15 minutes, typed in the browser's UTC+6 time (E10).
    const end = new Date(Date.now() + 15 * 60_000);
    end.setUTCSeconds(0, 0);
    const local = new Date(end.getTime() + BROWSER_OFFSET_HOURS * 3_600_000);
    const localValue = `${local.getUTCFullYear()}-${pad(local.getUTCMonth() + 1)}-${pad(local.getUTCDate())}T${pad(local.getUTCHours())}:${pad(local.getUTCMinutes())}`;
    await editor.radio("Until").click();
    await editor.field("End date and time").fill(localValue);

    await editor.switchFor(/^Details window/).click();
    await editor.field("Title").fill("E2E details");
    await page
      .getByRole("textbox", { name: "Content" })
      .fill("**Bold** and a [link](https://example.com)\n\n> [!NOTE]\n> Note text");
    await page.getByRole("tab", { name: "Preview", exact: true }).click();
    await expect(page.locator("strong", { hasText: "Bold" }).first()).toBeVisible();
    await expect(page.getByRole("link", { name: "link" }).first()).toHaveAttribute(
      "target",
      "_blank",
    );
    await expect(page.getByText("Note", { exact: true }).first()).toBeVisible();

    await editor.switchFor("Show to users").click();
    const saved = page.waitForRequest((req) => req.url().includes(bannersApi.save));
    await editor.save();
    const request = (await saved).postDataJSON() as {
      endsAt: string;
      apps: string[];
      allApps: boolean;
    };
    expect(request.endsAt).toBe(end.toISOString().replace(/\.\d{3}Z$/, "Z"));
    expect(request).toMatchObject({ allApps: false, apps: ["blocks-os"] });

    const list = new BannersListPage(page);
    await list.expectToast("Banner saved. Users see it within about 5 minutes.");
    const row = list.row(bannerName);
    await expect(row).toBeVisible({ timeout: 30_000 });
    await expect(page.getByRole("row").nth(1)).toContainText(bannerName);
    await expect(row).toContainText("Live");
    await expect(row).toContainText("Blocks OS");

    const rows = (await listBanners(page)).json.banners;
    bannerId = rows.find((b) => b.name === bannerName)!.id;

    // Users of Blocks OS get it within the cache window; IAM's users never do (H13, H4).
    await expect
      .poll(
        async () => {
          const active = await pageApi<{ banners: ActiveBanner[] }>(
            page,
            headers,
            "GET",
            bannersApi.active("blocks-os"),
          );
          return active.json.banners.find((b) => b.id === bannerId)?.details?.title ?? null;
        },
        { timeout: 60_000, intervals: [5_000] },
      )
      .toBe("E2E details");
    const iam = await pageApi<{ banners: ActiveBanner[] }>(
      page,
      headers,
      "GET",
      bannersApi.active("blocks-iam"),
    );
    expect(iam.json.banners.some((b) => b.id === bannerId)).toBe(false);
  });

  test("edits it, refuses a stale version and an unknown id", async ({ page }) => {
    expect(bannerId, "the banner was created").not.toBe("");
    await openEnvironment(page, rootItemId!, `platform-admin/banners/${bannerId}`);
    const editor = new BannerEditorPage(page);
    await expect(editor.field("Name")).toHaveValue(bannerName, { timeout: 30_000 });
    const before = (await getBanner(page, bannerId)).json.banner;

    await editor.field("Message").fill("E2E test banner (edited), please ignore.");
    await editor.save();
    await expect(new BannersListPage(page).heading()).toBeVisible({ timeout: 30_000 });
    const after = (await getBanner(page, bannerId)).json.banner;
    expect(after.version).toBe(before.version + 1);
    expect(after.message).toBe("E2E test banner (edited), please ignore.");

    const stale = await pageApi<{ errors?: Record<string, unknown> }>(
      page,
      headers,
      "POST",
      bannersApi.save,
      {
        ...after,
        version: before.version,
        message: "stale",
      },
    );
    expect(stale.status).toBe(409);
    expect(stale.json.errors).toHaveProperty("Version");
    expect((await getBanner(page, bannerId)).json.banner.message).toBe(after.message);

    const unknown = await getBanner(page, crypto.randomUUID());
    expect(unknown.status).toBe(404);
  });

  test("moves it in the list and refuses a reorder that misses a banner", async ({ page }) => {
    await openEnvironment(page, rootItemId!, "platform-admin/banners");
    const list = new BannersListPage(page);
    await expect(list.row(bannerName)).toBeVisible({ timeout: 30_000 });
    const before = (await listBanners(page)).json.banners;

    if (before.length >= 2) {
      const versions = Object.fromEntries(before.map((b) => [b.id, b.version]));
      await page.getByRole("button", { name: `Move ${bannerName} down` }).click();
      await list.expectToast("Order saved. Users see the new order within about 5 minutes.");
      const moved = (await listBanners(page)).json.banners;
      expect(moved.findIndex((b) => b.id === bannerId)).toBe(
        before.findIndex((b) => b.id === bannerId) + 1,
      );
      for (const banner of moved) expect(banner.version).toBe(versions[banner.id]);
      await page.getByRole("button", { name: `Move ${bannerName} up` }).click();
      await expect
        .poll(async () => (await listBanners(page)).json.banners.map((b) => b.id))
        .toEqual(before.map((b) => b.id));
    }

    const partial = await pageApi<{ errors?: Record<string, unknown> }>(
      page,
      headers,
      "POST",
      bannersApi.reorder,
      {
        ids: before.map((b) => b.id).slice(1),
      },
    );
    expect(partial.status).toBe(409);
    expect(partial.json.errors).toHaveProperty("Ids");
  });

  test("turns it off and deletes it", async ({ page }) => {
    await openEnvironment(page, rootItemId!, "platform-admin/banners");
    const list = new BannersListPage(page);
    await expect(list.row(bannerName)).toBeVisible({ timeout: 30_000 });

    await page.getByRole("switch", { name: `Show ${bannerName} to users` }).click();
    await list.expectToast(`“${bannerName}” is off. Users stop seeing it within about 5 minutes.`);
    await expect(list.row(bannerName)).toContainText("Off");

    await page.getByRole("button", { name: `Delete ${bannerName}` }).click();
    await expect(page.getByText("Delete this banner?")).toBeVisible();
    await page.getByRole("button", { name: "Delete", exact: true }).click();
    await list.expectToast("Banner deleted.");
    await expect(list.row(bannerName)).toHaveCount(0);
    expect((await getBanner(page, bannerId)).status).toBe(404);
  });

  test("stays fast up to the 100-banner cap, and refuses the 101st", async ({ page }) => {
    test.setTimeout(900_000);
    await openEnvironment(page, rootItemId!, "platform-admin/banners");
    const n = (await listBanners(page)).json.totalCount;
    const saveTimes: number[] = [];
    const created: string[] = [];
    for (let k = 1; k <= 100 - n; k++) {
      const save = await pageApi<{ banner: BannerBody }>(page, headers, "POST", bannersApi.save, {
        id: null,
        version: null,
        name: `${perfPrefix} ${k}`,
        message: "E2E perf banner, please ignore.",
        type: "Info",
        isClosable: true,
        allApps: true,
        apps: [],
        startsAt: null,
        endsAt: null,
        isEnabled: false,
        details: null,
      });
      expect(save.status).toBe(200);
      saveTimes.push(save.ms);
      created.push(save.json.banner.id);
    }
    if (saveTimes.length >= 20)
      expect(logTimes("Save", saveTimes)).toBeLessThanOrEqual(ADMIN_P95_MS);

    await listBanners(page);
    const listTimes: number[] = [];
    for (let i = 0; i < 100; i++) listTimes.push((await listBanners(page)).ms);
    expect(logTimes("List", listTimes)).toBeLessThanOrEqual(ADMIN_P95_MS);

    if (created.length >= 2) {
      const reorderTimes: number[] = [];
      for (let i = 0; i < 100; i++) {
        const ids = (await listBanners(page)).json.banners.map((b) => b.id);
        const a = ids.indexOf(created[0]);
        const b = ids.indexOf(created[1]);
        [ids[a], ids[b]] = [ids[b], ids[a]];
        const reorder = await pageApi(page, headers, "POST", bannersApi.reorder, { ids });
        expect(reorder.status).toBe(200);
        reorderTimes.push(reorder.ms);
      }
      expect(logTimes("Reorder", reorderTimes)).toBeLessThanOrEqual(ADMIN_P95_MS);
    }

    const over = await pageApi<{ errors?: Record<string, unknown> }>(
      page,
      headers,
      "POST",
      bannersApi.save,
      {
        id: null,
        version: null,
        name: `${perfPrefix} over`,
        message: "E2E perf banner, please ignore.",
        type: "Info",
        isClosable: true,
        allApps: true,
        apps: [],
        startsAt: null,
        endsAt: null,
        isEnabled: false,
        details: null,
      },
    );
    expect(over.status).toBe(400);
    expect(over.json.errors).toHaveProperty("Banners");

    const deleteTimes: number[] = [];
    for (const id of created) {
      const removed = await pageApi(page, headers, "DELETE", bannersApi.remove(id));
      expect(removed.status).toBe(200);
      deleteTimes.push(removed.ms);
    }
    if (deleteTimes.length >= 20)
      expect(logTimes("Delete", deleteTimes)).toBeLessThanOrEqual(ADMIN_P95_MS);
  });
});
