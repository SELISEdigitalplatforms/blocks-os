import type { Page, Request, Route } from "@playwright/test";
import { test, expect } from "../../support/test-base";
import { BulkKeyApi, largeFixturesEnabled } from "../../support/bulk-key-api";
import { TranslationsPage } from "../../support/pages/translations.page";

// SPEC12: deletes in the All view reload it from its first chunk when the client can't know the
// rows or the total that are left (the duplicates list, which is paged by offset, or a selection
// holding evicted keys), and patch it in place otherwise.
//
// The runner cannot seed real duplicates (see duplicate-keys.spec.ts), so the duplicates tests
// answer Key/Gets, Key/Delete and Key/DeleteKeys from an in-test list of twin rows. They prove the
// client's paging only; the server's duplicates semantics are covered by its own tests.

const isKeyGets = (url: string) => /\/Key\/Gets(\?|$)/.test(url);
const isDeleteKeys = (url: string) => /\/Key\/DeleteKeys(\?|$)/.test(url);
const isDeleteKey = (url: string) => /\/Key\/Delete(\?|$)/.test(url);
// Shared matchers: page.unroute finds a route by the same matcher and handler.
const keyGetsUrl = (url: URL) => isKeyGets(url.href);
const deleteKeysUrl = (url: URL) => isDeleteKeys(url.href);
const deleteKeyUrl = (url: URL) => isDeleteKey(url.href);

type KeyGetsBody = {
  pageNumber?: number;
  pageSize?: number;
  cursor?: string;
  includeTotalCount?: boolean;
  onlyDuplicates?: boolean;
};

const keyGetsBody = (request: Request) => (request.postDataJSON() ?? {}) as KeyGetsBody;
/** Only the All view's chunked query sends includeTotalCount; the paged list does not. */
const isAllViewRequest = (request: Request) =>
  request.method() === "POST" &&
  isKeyGets(request.url()) &&
  "includeTotalCount" in keyGetsBody(request);

/** Counts the All view's Key/Gets requests from now on. */
function countAllViewRequests(page: Page) {
  const seen: KeyGetsBody[] = [];
  const listener = (request: Request) => {
    if (isAllViewRequest(request)) seen.push(keyGetsBody(request));
  };
  page.on("request", listener);
  return {
    get requests() {
      return seen;
    },
    reset() {
      seen.length = 0;
    },
    stop() {
      page.off("request", listener);
    },
  };
}

const viewport = (page: Page) => page.getByTestId("language-table-viewport");
const scrollTop = (page: Page) => viewport(page).evaluate((element) => element.scrollTop);
const footer = (page: Page) => page.getByText(/^Showing [\d,]+ of [\d,]+ keys$/);
const selectedCount = (page: Page) =>
  page.locator('[aria-live="polite"]').filter({ hasText: /keys? selected/ });

async function confirmBulkDelete(page: Page) {
  await page.getByRole("button", { name: "Delete", exact: true }).click();
  const dialog = page.getByRole("dialog", { name: "Delete language keys?" });
  await dialog.getByRole("button", { name: "Delete", exact: true }).click();
}

async function deleteRowByName(page: Page, keyName: string) {
  await page
    .getByRole("button", { name: `Expand ${keyName}`, exact: true })
    .first()
    .click();
  await page
    .getByRole("button", { name: `Actions for ${keyName}`, exact: true })
    .first()
    .click();
  await page.getByRole("menuitem", { name: "Delete" }).click();
  const dialog = page.getByRole("dialog", { name: "Delete language key?" });
  await dialog.getByRole("button", { name: "Delete", exact: true }).click();
}

/** Scrolls the All view to its end, collecting each rendered row's key name by its row index. */
async function collectAllRows(page: Page, expectedCount: number): Promise<string[]> {
  const byIndex = new Map<number, string>();
  for (let attempt = 0; attempt < 200 && byIndex.size < expectedCount; attempt += 1) {
    const rows = await page.locator("tbody tr[aria-rowindex]").evaluateAll((elements) =>
      elements.map((row) => ({
        index: Number(row.getAttribute("aria-rowindex")),
        text: row.textContent ?? "",
      })),
    );
    for (const row of rows) {
      const name = /dup-\d{3}/.exec(row.text)?.[0];
      if (name) byIndex.set(row.index, name);
    }
    await viewport(page).evaluate((element) => {
      element.scrollTop += element.clientHeight;
    });
    await page.waitForTimeout(150);
  }
  return [...byIndex.entries()].sort(([a], [b]) => a - b).map(([, name]) => name);
}

/**
 * An in-test duplicates list: `pairCount` twin pairs, sorted by name. Deleting a row also drops
 * its twin, which is then no longer a duplicate, as the server does.
 */
class FakeDuplicates {
  rows: Array<{ itemId: string; keyName: string }>;

  constructor(
    readonly moduleId: string,
    pairCount: number,
  ) {
    this.rows = Array.from({ length: pairCount }, (_, pair) => {
      const keyName = `dup-${String(pair).padStart(3, "0")}`;
      return [
        { itemId: `${keyName}-a`, keyName },
        { itemId: `${keyName}-b`, keyName },
      ];
    }).flat();
  }

  remove(itemIds: string[]) {
    const names = new Set(
      this.rows.filter((row) => itemIds.includes(row.itemId)).map((row) => row.keyName),
    );
    const before = this.rows.length;
    this.rows = this.rows.filter((row) => !names.has(row.keyName));
    return before - this.rows.length;
  }

  page({ pageNumber = 0, pageSize = 100 }: KeyGetsBody) {
    const now = new Date().toISOString();
    const keys = this.rows.slice(pageNumber * pageSize, (pageNumber + 1) * pageSize).map((row) => ({
      ...row,
      moduleId: this.moduleId,
      resources: [],
      routes: [],
      glossaryIds: [],
      isPartiallyTranslated: false,
      lastUpdateDate: now,
      createDate: now,
      context: "",
    }));
    return {
      totalCount: this.rows.length,
      keys,
      hasMore: (pageNumber + 1) * pageSize < this.rows.length,
      nextCursor: null,
      duplicatesTruncated: false,
    };
  }

  /** Routes the duplicates list, its summary and both deletes to this list. */
  async install(page: Page) {
    await page.route(
      (url) => url.pathname.endsWith("/Key/GetDuplicateSummary"),
      (route) =>
        route.fulfill({
          json: {
            keyGroupCount: this.rows.length / 2,
            duplicateKeyRowCount: this.rows.length,
            extraKeyCount: this.rows.length / 2,
            moduleGroupCount: 0,
            extraModuleCount: 0,
            keyUniquenessEnforced: false,
            moduleUniquenessEnforced: false,
          },
        }),
    );
    await page.route(keyGetsUrl, (route: Route) => {
      const body = keyGetsBody(route.request());
      if (!body.onlyDuplicates) return route.fallback();
      return route.fulfill({ json: this.page(body) });
    });
    await page.route(deleteKeysUrl, (route) => {
      const { itemIds = [] } = (route.request().postDataJSON() ?? {}) as { itemIds?: string[] };
      this.remove(itemIds);
      return route.fulfill({
        json: { isSuccess: true, errors: null, matchedCount: itemIds.length },
      });
    });
    await page.route(deleteKeyUrl, (route) => {
      const itemId = new URL(route.request().url()).searchParams.get("itemId") ?? "";
      this.remove([itemId]);
      return route.fulfill({ json: { isSuccess: true, errors: null } });
    });
  }
}

async function openAllView(page: Page, moduleName: string, count: number, duplicates = false) {
  await page.reload();
  const translations = new TranslationsPage(page);
  await translations.expectPageLoaded();
  await translations.openModulesFilter();
  await translations.selectModuleFilterOption(moduleName);
  await translations.closeFilterPopover();
  if (duplicates) {
    await page.getByTestId("duplicate-keys-chip").click();
    await expect(page).toHaveURL(/duplicates=true/);
  }
  await translations.openPageSizeOptions();
  const allOption = `All (${count})`;
  await expect(page.getByRole("option", { name: allOption })).toBeVisible({ timeout: 30_000 });
  await translations.choosePageSizeOption(allOption);
  await expect(page.locator("tbody tr[aria-rowindex]").first()).toBeVisible({ timeout: 30_000 });
}

test.describe("All view deletes with offset paging and stale totals (SPEC12)", () => {
  test("duplicates bulk delete reloads page 0 and pages on without gaps (H1, H3, H4, H8, C12)", async ({
    page,
  }) => {
    test.setTimeout(240_000);
    const api = await BulkKeyApi.capture(page);
    const moduleName = `del-paging-${Date.now()}`;
    const moduleId = await api.createModule(moduleName);
    const fake = new FakeDuplicates(moduleId, 125);
    try {
      await fake.install(page);
      await openAllView(page, moduleName, 250, true);
      const requests = countAllViewRequests(page);

      const rows = page.getByRole("checkbox", { name: "Select row" });
      await rows.nth(0).check();
      await rows.nth(2).check();
      await viewport(page).evaluate((element) => {
        element.scrollTop = 600;
      });
      requests.reset();
      await confirmBulkDelete(page);
      await expect(page.getByText("Keys deleted successfully").first()).toBeVisible();

      // Two rows from two pairs: their twins leave the list too.
      await expect(footer(page)).toContainText("of 246 keys");
      expect(requests.requests).toHaveLength(1);
      expect(requests.requests[0]).toMatchObject({
        pageNumber: 0,
        pageSize: 100,
        onlyDuplicates: true,
        includeTotalCount: true,
      });
      expect(await scrollTop(page)).toBe(0);
      await expect(selectedCount(page)).toHaveCount(0);

      const rendered = await collectAllRows(page, fake.rows.length);
      expect(rendered).toEqual(fake.rows.map((row) => row.keyName));
      expect(requests.requests.map((body) => body.pageNumber)).toEqual([0, 1, 2]);
      requests.stop();
    } finally {
      await api.removeModule(moduleId);
    }
  });

  test("duplicates single-row delete reloads page 0 (H2, H8, C8)", async ({ page }) => {
    test.setTimeout(240_000);
    const api = await BulkKeyApi.capture(page);
    const moduleName = `del-paging-${Date.now()}`;
    const moduleId = await api.createModule(moduleName);
    const fake = new FakeDuplicates(moduleId, 125);
    try {
      await fake.install(page);
      await openAllView(page, moduleName, 250, true);
      await page.getByRole("checkbox", { name: /^Select all loaded/ }).check();
      const requests = countAllViewRequests(page);

      await deleteRowByName(page, "dup-000");
      await expect(page.getByText("Deleted successfully").first()).toBeVisible();

      await expect(footer(page)).toContainText("of 248 keys");
      expect(requests.requests).toHaveLength(1);
      expect(requests.requests[0]).toMatchObject({ pageNumber: 0, includeTotalCount: true });
      expect(await scrollTop(page)).toBe(0);
      // Select-all ended with the reset, so no reloaded row is ticked.
      await expect(selectedCount(page)).toHaveCount(0);
      await expect(page.getByRole("checkbox", { name: "Select row", checked: true })).toHaveCount(
        0,
      );
      requests.stop();
    } finally {
      await api.removeModule(moduleId);
    }
  });

  test("a delete holding evicted keys reloads with the server's total, and all-matching is accepted (H5, H6, H7)", async ({
    page,
  }) => {
    test.skip(!largeFixturesEnabled(), "Set E2E_LARGE_FIXTURES=1 to seed 5,200 keys");
    test.setTimeout(900_000);
    const api = await BulkKeyApi.capture(page);
    const moduleName = `del-paging-${Date.now()}`;
    const moduleId = await api.createModule(moduleName);
    try {
      await api.seedKeys(moduleId, moduleName, 5_200, await api.defaultCulture());
      await expect.poll(() => api.countKeys(moduleId), { timeout: 300_000 }).toBe(5_200);
      await openAllView(page, moduleName, 5200);
      await page.getByRole("checkbox", { name: /^Select all loaded/ }).check();

      // Scroll until the first chunk is evicted.
      const backToTop = page.getByRole("button", { name: "Back to top", exact: true });
      for (let attempt = 0; attempt < 80 && !(await backToTop.isVisible()); attempt += 1) {
        await viewport(page).evaluate((element) => {
          element.scrollTop = element.scrollHeight;
        });
        await page.waitForTimeout(500);
      }
      await expect(backToTop).toBeVisible();
      // Keep one loaded row, so the delete doesn't empty the loaded rows.
      await page.getByRole("checkbox", { name: "Select row" }).first().uncheck();
      const requests = countAllViewRequests(page);

      await confirmBulkDelete(page);
      await expect(page.getByText("Keys deleted successfully").first()).toBeVisible({
        timeout: 120_000,
      });
      await expect(selectedCount(page)).toHaveCount(0);
      const remaining = await api.countKeys(moduleId);
      await expect(footer(page)).toContainText(`of ${remaining.toLocaleString()} keys`);
      expect(requests.requests.filter((body) => body.includeTotalCount)).toHaveLength(1);
      expect(await scrollTop(page)).toBe(0);

      await page.getByRole("checkbox", { name: /^Select all loaded/ }).check();
      await page
        .getByRole("button", { name: `Select all ${remaining} keys matching these filters` })
        .click();
      const response = page.waitForResponse(
        (r) => isDeleteKeys(r.url()) && r.request().method() === "DELETE",
      );
      await confirmBulkDelete(page);
      expect((await response).status()).toBe(200);
      await expect(page.getByText("Keys deleted successfully").first()).toBeVisible();
      await expect(page.getByText(/matching your filters changed/)).toHaveCount(0);
      await expect.poll(() => api.countKeys(moduleId), { timeout: 120_000 }).toBe(0);
      requests.stop();
    } finally {
      await api.removeModule(moduleId);
    }
  });

  test("a cursor delete of loaded rows patches in place with no request (H9, C12)", async ({
    page,
  }) => {
    test.setTimeout(240_000);
    const api = await BulkKeyApi.capture(page);
    const moduleName = `del-paging-${Date.now()}`;
    const moduleId = await api.createModule(moduleName);
    try {
      await api.seedKeys(moduleId, moduleName, 250, await api.defaultCulture());
      await expect.poll(() => api.countKeys(moduleId), { timeout: 120_000 }).toBe(250);
      await openAllView(page, moduleName, 250);
      const rows = page.getByRole("checkbox", { name: "Select row" });
      for (const index of [0, 1, 2]) await rows.nth(index).check();
      const requests = countAllViewRequests(page);

      await confirmBulkDelete(page);
      await expect(page.getByText("Keys deleted successfully").first()).toBeVisible();

      await expect(footer(page)).toContainText("of 247 keys");
      expect(requests.requests).toHaveLength(0);
      requests.stop();
    } finally {
      await api.removeModule(moduleId);
    }
  });

  test("deleting every loaded row reloads from the top (H10, H8)", async ({ page }) => {
    test.setTimeout(240_000);
    const api = await BulkKeyApi.capture(page);
    const moduleName = `del-paging-${Date.now()}`;
    const moduleId = await api.createModule(moduleName);
    try {
      await api.seedKeys(moduleId, moduleName, 250, await api.defaultCulture());
      await expect.poll(() => api.countKeys(moduleId), { timeout: 120_000 }).toBe(250);
      await openAllView(page, moduleName, 250);
      // Load the second chunk: 200 of 250.
      await expect
        .poll(
          async () => {
            await viewport(page).evaluate((element) => {
              element.scrollTop = element.scrollHeight;
            });
            return (await footer(page).textContent()) ?? "";
          },
          { timeout: 30_000 },
        )
        .toContain("Showing 200 of 250 keys");
      await page.getByRole("checkbox", { name: /^Select all loaded/ }).check();
      const requests = countAllViewRequests(page);

      await confirmBulkDelete(page);
      await expect(page.getByText("Keys deleted successfully").first()).toBeVisible();

      await expect(footer(page)).toHaveText("Showing 50 of 50 keys");
      expect(requests.requests).toHaveLength(1);
      expect(requests.requests[0]).toMatchObject({ includeTotalCount: true });
      expect(await scrollTop(page)).toBe(0);
      requests.stop();
    } finally {
      await api.removeModule(moduleId);
    }
  });

  test("refused, failed and paged deletes, and a failed reload (C1, C2, C7, C11)", async ({
    page,
  }) => {
    test.setTimeout(240_000);
    const api = await BulkKeyApi.capture(page);
    const moduleName = `del-paging-${Date.now()}`;
    const moduleId = await api.createModule(moduleName);
    const fake = new FakeDuplicates(moduleId, 125);
    try {
      await fake.install(page);
      await openAllView(page, moduleName, 250, true);
      const requests = countAllViewRequests(page);
      const rows = page.getByRole("checkbox", { name: "Select row" });
      await rows.nth(0).check();

      // Each override is registered after the fake's routes, so it answers first until removed.
      await test.step("a refused delete changes nothing (C1)", async () => {
        const refuse = (route: Route) =>
          route.fulfill({ json: { isSuccess: false, errors: { k: "refused" } } });
        await page.route(deleteKeysUrl, refuse);
        await confirmBulkDelete(page);
        await expect(page.getByRole("dialog")).toBeVisible();
        await page.keyboard.press("Escape");
        await expect(selectedCount(page)).toContainText("1 of 250 keys selected");
        expect(requests.requests).toHaveLength(0);
        await page.unroute(deleteKeysUrl, refuse);
      });

      await test.step("a failed request changes nothing (C2)", async () => {
        const abort = (route: Route) => route.abort();
        await page.route(deleteKeysUrl, abort);
        await confirmBulkDelete(page);
        await expect(page.getByRole("dialog")).toBeVisible();
        await page.keyboard.press("Escape");
        await expect(selectedCount(page)).toContainText("1 of 250 keys selected");
        expect(requests.requests).toHaveLength(0);
        await page.unroute(deleteKeysUrl, abort);
      });

      await test.step("a failed reload offers Retry (C7)", async () => {
        const fail = (route: Route) =>
          keyGetsBody(route.request()).onlyDuplicates
            ? route.fulfill({ status: 500, json: { error: "down" } })
            : route.fallback();
        await page.route(keyGetsUrl, fail);
        await confirmBulkDelete(page);
        await expect(page.getByText("Couldn't load more keys.").first()).toBeVisible();
        await page.unroute(keyGetsUrl, fail);
        await page.getByRole("button", { name: "Retry" }).first().click();
        await expect(footer(page)).toContainText("of 248 keys");
      });

      await test.step("a paged-view delete sends no All-view request (C11)", async () => {
        const translations = new TranslationsPage(page);
        await translations.openPageSizeOptions();
        await translations.choosePageSizeOption("10");
        await expect(page.getByRole("checkbox", { name: "Select row" }).first()).toBeVisible();
        requests.reset();
        await page.getByRole("checkbox", { name: "Select row" }).first().check();
        await confirmBulkDelete(page);
        await expect(page.getByText("Keys deleted successfully").first()).toBeVisible();
        expect(requests.requests).toHaveLength(0);
      });
      requests.stop();
    } finally {
      await api.removeModule(moduleId);
    }
  });
});
