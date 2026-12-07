import fs from "fs";
import path from "path";
import type { Page, Request, Route } from "@playwright/test";
import { test, expect } from "../../support/test-base";
import { BulkKeyApi } from "../../support/bulk-key-api";
import {
  KeyDetailsPage,
  LocalizationApi,
  TranslationsPage,
} from "../../support/pages/translations.page";
import { e2eBaseUrl } from "../../support/env";

/**
 * SPEC11: a failed Edit Translation save leaves the stored value, and polling is bounded.
 * Routes prove client behaviour only; steps 3, 6, 7 and 8 need the real worker and notification
 * service to prove the end-to-end completion.
 */

const isKeyGet = (url: string) => /\/Key\/Get(\?|$)/.test(url);
const isKeyGets = (url: string) => /\/Key\/Gets(\?|$)/.test(url);
// Shared matcher: page.unroute finds a route by the same matcher and handler.
const keyGetUrl = (url: URL) => isKeyGet(url.href);

type KeyGetsBody = {
  pageNumber?: number;
  pageSize?: number;
  cursor?: string;
  includeTotalCount?: boolean;
};

const keyGetsBody = (request: Request) => (request.postDataJSON() ?? {}) as KeyGetsBody;
const isProbe = (request: Request) => {
  if (!isKeyGets(request.url()) || request.method() !== "POST") return false;
  const body = request.postDataJSON() as KeyGetsBody | null;
  return body?.pageSize === 1 && body?.includeTotalCount === true;
};
/** The All view's chunks carry includeTotalCount (true only on the first); the paged list does not. */
const isAllViewChunk = (body: KeyGetsBody) => "includeTotalCount" in body && body.pageSize !== 1;
const isAllViewFirstChunk = (body: KeyGetsBody) =>
  isAllViewChunk(body) && body.includeTotalCount === true && !body.cursor;
const isPagedListRequest = (body: KeyGetsBody) =>
  !("includeTotalCount" in body) && (body.pageSize ?? 0) > 1;

/** Counts Key/Get and Key/Gets requests from the moment it is created. */
function countKeyRequests(page: Page) {
  const counts = { get: 0, gets: 0, probes: 0 };
  page.on("request", (request) => {
    if (isKeyGet(request.url())) counts.get += 1;
    if (isKeyGets(request.url())) {
      counts.gets += 1;
      if (isProbe(request)) counts.probes += 1;
    }
  });
  return counts;
}

/** Counts the Key/Get requests for one key until stopped. */
function countKeyGetsFor(page: Page, keyId: string) {
  let count = 0;
  const listener = (request: Request) => {
    if (!isKeyGet(request.url())) return;
    if (new URL(request.url()).searchParams.get("itemId") === keyId) count += 1;
  };
  page.on("request", listener);
  return {
    get count() {
      return count;
    },
    stop: () => page.off("request", listener),
  };
}

/** Logs every Key/Gets list request with the time it was seen, until stopped. */
function logKeyGets(page: Page) {
  const seen: { at: number; body: KeyGetsBody }[] = [];
  const listener = (request: Request) => {
    if (isKeyGets(request.url()) && request.method() === "POST") {
      seen.push({ at: Date.now(), body: keyGetsBody(request) });
    }
  };
  page.on("request", listener);
  return {
    since: (at: number, matches: (body: KeyGetsBody) => boolean) =>
      seen.filter((entry) => entry.at >= at && matches(entry.body)).length,
    stop: () => page.off("request", listener),
  };
}

type TranslateEventLog = { __e2eTranslateEvents?: { at: number; detail: string }[] };

/**
 * Records every `translate-all` notification the app receives (a window CustomEvent dispatched by
 * genesis-os), with the browser's time. Applies from the next navigation on.
 */
async function recordTranslateEvents(page: Page) {
  await page.addInitScript(() => {
    const log = window as unknown as TranslateEventLog;
    log.__e2eTranslateEvents = [];
    window.addEventListener("translate-all", (event) => {
      const { detail } = event as CustomEvent;
      let text = "";
      try {
        text = typeof detail === "string" ? detail : JSON.stringify(detail);
      } catch {
        // An unserializable detail still counts as an event.
      }
      log.__e2eTranslateEvents?.push({ at: Date.now(), detail: text });
    });
  });
}

/** Waits for a `translate-all` event received at or after `since`; returns its time. */
async function waitForTranslateEvent(
  page: Page,
  since: number,
  timeout: number,
  matches: (detail: string) => boolean = () => true,
) {
  let found: number | undefined;
  await expect
    .poll(
      async () => {
        const events = await page.evaluate(
          () => (window as unknown as TranslateEventLog).__e2eTranslateEvents ?? [],
        );
        found = events.find((event) => event.at >= since && matches(event.detail))?.at;
        return found !== undefined;
      },
      { timeout, intervals: [2_000] },
    )
    .toBe(true);
  return found!;
}

/** A Translate All completion, or an event without a ResponseKey (the client reads it as any kind). */
const isTranslateAllEvent = (detail: string) =>
  detail.includes("Translate All") || !detail.includes("Translate Key");

/**
 * Answers every Key/Get after a key's first one (its baseline) with that first answer, so its polls
 * never see a change and keep polling on schedule. Returns the function that removes the route.
 */
async function freezeKeyGets(page: Page) {
  const first = new Map<string, unknown>();
  const handler = async (route: Route) => {
    const itemId = new URL(route.request().url()).searchParams.get("itemId") ?? "";
    const cached = first.get(itemId);
    if (cached) return route.fulfill({ json: cached });
    const response = await route.fetch();
    const json: unknown = await response.json();
    first.set(itemId, json);
    return route.fulfill({ response, json });
  };
  await page.route(keyGetUrl, handler);
  return () => page.unroute(keyGetUrl, handler);
}

const IMPORT_TEMPLATE = path.resolve(__dirname, "../../test-data/Uilm_template.json");

type ImportTemplateKey = {
  Module: string;
  Resources: { Value: string; Culture: string; CharacterLength: number }[];
};

/**
 * Keys are imported through the review wizard (SPEC21, 84741642), which refuses a file whose keys are
 * all unchanged ("Nothing to import"). Writes the JSON template's keys into `moduleName` with
 * `greeting` as the first key's value, so a re-import changes one value and adds no key.
 */
function writeImportFile(moduleName: string, greeting: string) {
  const template = JSON.parse(fs.readFileSync(IMPORT_TEMPLATE, "utf8")) as ImportTemplateKey[];
  const keys = template.map((key, index) => ({
    ...key,
    Module: moduleName,
    Resources:
      index === 0
        ? key.Resources.map((resource) => ({
            ...resource,
            Value: greeting,
            CharacterLength: greeting.length,
          }))
        : key.Resources,
  }));
  const file = test.info().outputPath(`${moduleName}-${Date.now()}.json`);
  fs.writeFileSync(file, JSON.stringify(keys, null, 2));
  return file;
}

/** Choose file → Review changes in the Import keys wizard (SPEC21). */
async function reviewImport(page: Page, filePath: string) {
  const translations = new TranslationsPage(page);
  await translations.openImportExportMenu();
  await translations.openImportKeysModal();
  await translations.uploadJsonFile(filePath);
  await translations.clickReviewChanges();
  await translations.expectReviewLoaded();
}

/**
 * Starts the reviewed import and closes the wizard; the page tracks the import from then on. Step 3
 * shows "Import started", or the result when the notification came first.
 */
async function startReviewedImport(page: Page) {
  const translations = new TranslationsPage(page);
  await expect(translations.importSubmitButton()).toBeEnabled();
  await translations.importSubmitButton().click();
  await expect(
    page.getByTestId("import-started").or(page.getByTestId("import-result")),
  ).toBeVisible({ timeout: 60_000 });
  await translations.closeImportDialogFooter();
}

/** The View Details card of one language: its name, Edit button and stored value. */
const languageCard = (page: Page, languageName: string) =>
  page.getByText(languageName, { exact: true }).locator("xpath=../..");

const escapeRegex = (value: string) => value.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
const viewport = (page: Page) => page.getByTestId("language-table-viewport");
const scrollTop = (page: Page) => viewport(page).evaluate((element) => element.scrollTop);
const footer = (page: Page) => page.getByText(/^Showing [\d,]+ of [\d,]+ keys$/);

async function resolveLanguages(api: LocalizationApi) {
  const languages = await api.languages();
  const source = languages.find((language) => language.isDefault) ?? languages[0];
  const targets = languages.filter((language) => language.languageCode !== source?.languageCode);
  return { source, targets };
}

async function openDetails(page: Page, keyId: string) {
  await new KeyDetailsPage(page).navigateTo(keyId, e2eBaseUrl());
}

async function confirmDetailsAutoTranslate(page: Page) {
  await page
    .getByRole("button")
    .filter({ has: page.locator(".lucide-ellipsis-vertical") })
    .click();
  await page.getByText("Auto-translate", { exact: true }).click();
  await page.getByRole("button", { name: "Yes" }).click();
}

/** Filters the table to one module, from a fresh load of the Translations page. */
async function filterToModule(page: Page, moduleName: string) {
  const translations = new TranslationsPage(page);
  await translations.expectPageLoaded();
  await translations.openModulesFilter();
  await translations.selectModuleFilterOption(moduleName);
  await translations.closeFilterPopover();
}

async function switchToAllView(page: Page, count?: number) {
  await new TranslationsPage(page).openPageSizeOptions();
  const name = count === undefined ? /^All \(\d+\)$/ : `All (${count})`;
  const option = page.getByRole("option", { name, exact: true });
  await expect(option).toBeVisible({ timeout: 30_000 });
  await option.click();
  await expect(page.locator("tbody tr[aria-rowindex]").first()).toBeVisible({ timeout: 30_000 });
}

test.describe("SPEC11 translation polling", () => {
  test("failed save, idle details page, per-key polling and bulk refresh", async ({ page }) => {
    test.setTimeout(2_400_000);
    const api = await LocalizationApi.capture(page);
    await recordTranslateEvents(page);
    const { source, targets } = await resolveLanguages(api);
    test.skip(!source || targets.length < 2, "needs a project with at least three languages");
    const [first, second] = targets;
    const moduleName = `poll-${Date.now()}`;
    const moduleId = await api.createModule(moduleName);

    try {
      // plain-1: details page (3); plain-2: two rows (4); plain-4/5: re-render (5);
      // plain-3: bulk, paged (6); plain-6/7: bulk, All view (6).
      const keyIds: string[] = [];
      for (let index = 1; index <= 7; index += 1) {
        keyIds.push(
          await api.createKey({
            keyName: `${moduleName}-plain-${index}`,
            moduleId,
            culture: source.languageCode,
            value: `Plain value ${index}`,
          }),
        );
      }
      const translatedKeyId = await api.createKey({
        keyName: `${moduleName}-translated`,
        moduleId,
        culture: source.languageCode,
        value: "Translated value",
        translations: [{ culture: first.languageCode, value: "Stored translation" }],
      });

      await test.step("1. A failed save leaves the stored value (C1, C3)", async () => {
        await openDetails(page, translatedKeyId);
        await page.route("**/Key/Save", (route) => route.abort(), { times: 1 });
        await languageCard(page, first.languageName).getByRole("button", { name: "Edit" }).click();
        const dialog = page.getByRole("dialog", { name: "Edit translation" });
        await dialog.getByRole("textbox").fill("Unsaved text");
        await dialog.getByRole("button", { name: "Save" }).click();
        await expect(page.getByText("Error", { exact: true }).first()).toBeVisible();
        await expect(dialog).toBeVisible();
        await dialog.getByRole("button", { name: "Cancel" }).click();
        await expect(languageCard(page, first.languageName)).toContainText("Stored translation");

        await page.unroute("**/Key/Save");
        await languageCard(page, second.languageName).getByRole("button", { name: "Edit" }).click();
        const secondDialog = page.getByRole("dialog", { name: "Edit translation" });
        await secondDialog.getByRole("textbox").fill("Second language");
        const save = page.waitForRequest(
          (r) => r.url().includes("/Key/Save") && r.method() === "POST",
        );
        await secondDialog.getByRole("button", { name: "Save" }).click();
        const body = (await save).postDataJSON() as {
          resources: { culture: string; value: string }[];
        };
        expect(body.resources).toContainEqual(
          expect.objectContaining({ culture: first.languageCode, value: "Stored translation" }),
        );
        expect(body.resources).toContainEqual(
          expect.objectContaining({ culture: second.languageCode, value: "Second language" }),
        );
      });

      await test.step("2. An idle details page sends no further Key/Get (H4)", async () => {
        const counts = countKeyRequests(page);
        await page.reload();
        await expect(page.getByRole("heading", { level: 1 })).toBeVisible({ timeout: 15_000 });
        await page.waitForTimeout(60_000);
        expect(counts.get).toBe(1);
      });

      await test.step("3. Details Auto-translate polls until the values change (H5, C8)", async () => {
        await openDetails(page, keyIds[0]);
        const counts = countKeyRequests(page);
        await confirmDetailsAutoTranslate(page);
        await expect(languageCard(page, first.languageName)).not.toContainText("No translation", {
          timeout: 130_000,
        });
        const afterDone = counts.get;
        // Baseline + at most 40 polls (+ the refetch of the details query on completion).
        expect(afterDone).toBeLessThanOrEqual(42);
        await page.waitForTimeout(10_000);
        expect(counts.get).toBe(afterDone);
      });

      const translations = new TranslationsPage(page);
      const openModuleTable = async () => {
        await page.goto(page.url().replace(/\/translations\/.*$/, "/translations"));
        await filterToModule(page, moduleName);
      };
      // The key's own row (the one with its Expand/Collapse button), not its expanded details row.
      const rowOf = (keyName: string) =>
        page.getByRole("row").filter({
          has: page.getByRole("button", {
            name: new RegExp(`^(Expand|Collapse) ${escapeRegex(keyName)}$`),
          }),
        });
      const translateRow = async (keyName: string) => {
        const expand = page.getByRole("button", { name: `Expand ${keyName}`, exact: true });
        if (await expand.isVisible()) await expand.click();
        await page.getByRole("button", { name: `Actions for ${keyName}`, exact: true }).click();
        await page.getByRole("menuitem", { name: "Translate" }).click();
        await page
          .getByRole("dialog", { name: "Auto-translate this key?" })
          .getByRole("button", { name: "Translate", exact: true })
          .click();
      };
      const bulkTranslateSelected = async () => {
        await page.getByRole("button", { name: "Translate", exact: true }).click();
        await page
          .getByRole("dialog", { name: "Auto-translate selected keys?" })
          .getByRole("button", { name: "Translate", exact: true })
          .click();
      };

      await test.step("4. Two rows translate and settle separately (H6, H7, C6)", async () => {
        await openModuleTable();
        const counts = countKeyRequests(page);
        await translateRow(`${moduleName}-translated`);
        await translateRow(`${moduleName}-plain-2`);
        await expect(rowOf(`${moduleName}-plain-2`)).toContainText("Translating...");
        await expect(rowOf(`${moduleName}-plain-2`)).not.toContainText("Translating...", {
          timeout: 130_000,
        });
        await expect(rowOf(`${moduleName}-translated`)).not.toContainText("Translating...", {
          timeout: 130_000,
        });
        // Two baselines and at most 40 polls each.
        expect(counts.get).toBeLessThanOrEqual(2 + 2 * 40);
      });

      await test.step("5. Re-rendering the table keeps each poll's schedule (C5)", async () => {
        await openModuleTable();
        const viewLanguages = await translations.getViewLanguageNames();
        const toggled =
          viewLanguages.find((name) => name !== source.languageName) ?? viewLanguages[0];
        expect(toggled, "a language column to toggle").toBeTruthy();
        // Polls see the baseline until the route is removed, so neither key completes while measured.
        const unfreeze = await freezeKeyGets(page);
        const windowMs = 30_000;

        const measurePolls = async (keyName: string, keyId: string, rerender: boolean) => {
          const accepted = page.waitForResponse((r) => /\/Key\/TranslateKey(\?|$)/.test(r.url()));
          await translateRow(keyName);
          await accepted;
          await expect(rowOf(keyName)).toContainText("Translating...");
          const polls = countKeyGetsFor(page, keyId);
          let toggles = 0;
          const end = Date.now() + windowMs;
          while (Date.now() < end) {
            if (rerender) {
              // The language column goes off and on about once a second.
              await translations.toggleViewLanguage(toggled!);
              toggles += 1;
              await page.waitForTimeout(500);
            } else {
              await page.waitForTimeout(1_000);
            }
          }
          polls.stop();
          if (toggles % 2 === 1) await translations.toggleViewLanguage(toggled!);
          return polls.count;
        };

        const unmodified = await measurePolls(`${moduleName}-plain-4`, keyIds[3], false);
        const rerendered = await measurePolls(`${moduleName}-plain-5`, keyIds[4], true);
        // One poll every 3 s; a re-render that restarted or dropped the schedule changes the count.
        expect(unmodified).toBeGreaterThanOrEqual(Math.floor(windowMs / 3_000) - 1);
        expect(Math.abs(rerendered - unmodified)).toBeLessThanOrEqual(1);

        await unfreeze();
        // Done on the next real poll, or at the cap of 40 attempts.
        for (const keyName of [`${moduleName}-plain-4`, `${moduleName}-plain-5`]) {
          await expect(rowOf(keyName)).not.toContainText("Translating...", { timeout: 130_000 });
        }
      });

      await test.step("6. Bulk translate refreshes the paged list on its event (H8)", async () => {
        await openModuleTable();
        await rowOf(`${moduleName}-plain-3`).getByRole("checkbox").check();
        const requests = logKeyGets(page);
        const started = Date.now();
        await bulkTranslateSelected();
        const eventAt = await waitForTranslateEvent(page, started, 300_000);
        await expect
          .poll(() => requests.since(eventAt, isPagedListRequest), { timeout: 30_000 })
          .toBeGreaterThanOrEqual(1);
        await expect(rowOf(`${moduleName}-plain-3`)).not.toContainText("_", { timeout: 300_000 });
        requests.stop();
      });

      await test.step("6. Bulk translate reloads the All view from its first chunk, at the top (H8)", async () => {
        await openModuleTable();
        await switchToAllView(page);
        const bulkKeys = [`${moduleName}-plain-6`, `${moduleName}-plain-7`];
        for (const keyName of bulkKeys) await rowOf(keyName).getByRole("checkbox").check();
        const requests = logKeyGets(page);
        const started = Date.now();
        await bulkTranslateSelected();
        const eventAt = await waitForTranslateEvent(page, started, 300_000);
        // The reset shows the skeleton and refetches the first chunk only (no cursor).
        await expect
          .poll(() => requests.since(eventAt, isAllViewFirstChunk), { timeout: 30_000 })
          .toBeGreaterThanOrEqual(1);
        await expect.poll(() => scrollTop(page)).toBe(0);
        for (const keyName of bulkKeys) {
          await expect(rowOf(keyName)).not.toContainText("_", { timeout: 300_000 });
        }
        requests.stop();
      });

      await test.step("7. Auto-translate all reloads the list on its completion event (H9)", async () => {
        await openModuleTable();
        const requests = logKeyGets(page);
        const started = Date.now();
        const accepted = page.waitForResponse((r) => /\/Key\/TranslateAll(\?|$)/.test(r.url()));
        await translations.openAutoTranslateAll();
        await translations.confirmAutoTranslate();
        const body = (await (await accepted).json()) as { isSuccess?: boolean };
        expect(body.isSuccess).toBe(true);
        // The mutation itself refreshes the page once; only requests after the event count.
        const eventAt = await waitForTranslateEvent(page, started, 600_000, isTranslateAllEvent);
        await expect
          .poll(() => requests.since(eventAt, isPagedListRequest), { timeout: 30_000 })
          .toBeGreaterThanOrEqual(1);
        requests.stop();
      });
    } finally {
      await api.deleteModule(moduleId);
    }
  });

  test("8. Re-importing existing keys completes on the notification (H10, C14, C17)", async ({
    page,
  }) => {
    test.setTimeout(1_800_000);
    const api = await BulkKeyApi.capture(page);
    const expectImportComplete = () =>
      expect(page.getByText("Import complete", { exact: true }).first()).toBeVisible({
        timeout: 300_000,
      });
    // The imported keys go to a module of this run (removed at the end), not to a shared one.
    const importModule = `poll-import-${Date.now()}`;
    const importModuleId = await api.createModule(importModule);
    try {
      // The first import adds every key; the second one changes one value and adds none.
      for (const run of ["seed", "re-import"]) {
        await reviewImport(page, writeImportFile(importModule, `Hello ${run} ${Date.now()}`));
        const counts = countKeyRequests(page);
        await startReviewedImport(page);
        await expectImportComplete();
        if (run === "re-import") {
          const afterComplete = counts.gets;
          await page.waitForTimeout(6 * 60_000 - 1);
          expect(counts.gets).toBe(afterComplete);
        }
      }
      // The same re-import, with the All view of a 300-key module active and fully loaded.
      const moduleName = `poll-all-${Date.now()}`;
      const moduleId = await api.createModule(moduleName);
      try {
        await api.seedKeys(moduleId, moduleName, 300, await api.defaultCulture());
        await expect.poll(() => api.countKeys(moduleId), { timeout: 120_000 }).toBe(300);
        await page.reload();
        await filterToModule(page, moduleName);
        await switchToAllView(page, 300);
        await expect
          .poll(
            async () => {
              await viewport(page).evaluate((element) => {
                element.scrollTop = element.scrollHeight;
              });
              return footer(page).textContent();
            },
            { timeout: 60_000 },
          )
          .toBe("Showing 300 of 300 keys");
        // Back to the top without a reset, so the completion refetch does not also load the next chunk.
        await viewport(page).evaluate((element) => {
          element.scrollTop = 0;
        });

        await reviewImport(page, writeImportFile(importModule, `Hello all view ${Date.now()}`));
        const requests = logKeyGets(page);
        const counts = countKeyRequests(page);
        const started = Date.now();
        await startReviewedImport(page);
        await expectImportComplete();
        const completedAt = Date.now();
        // While processing, only probes; at completion, one first-chunk request (C17).
        expect(requests.since(started, isAllViewChunk)).toBe(1);
        expect(requests.since(started, isAllViewFirstChunk)).toBe(1);
        expect(requests.since(started, isPagedListRequest)).toBe(0);
        const afterComplete = counts.gets;
        await page.waitForTimeout(6 * 60_000 - 1);
        expect(counts.gets).toBe(afterComplete);
        expect(requests.since(completedAt, () => true)).toBe(0);
        requests.stop();
      } finally {
        await api.removeModule(moduleId);
      }
    } finally {
      await api.removeModule(importModuleId);
    }
  });

  test("9. Without a notification, probes stop at 60 and the import shows as delayed (C14)", async ({
    page,
  }) => {
    test.setTimeout(600_000);
    // Swallow the import notification before the app's listener sees it.
    await page.addInitScript(() => {
      window.addEventListener("language-import-export", (event) =>
        event.stopImmediatePropagation(),
      );
    });
    const api = await BulkKeyApi.capture(page);
    // The import progress state is the table's empty state, so the table shows an empty module.
    const moduleName = `poll-delayed-${Date.now()}`;
    const moduleId = await api.createModule(moduleName);
    try {
      await page.reload();
      await filterToModule(page, moduleName);
      // Probes always report the same total, so the count never grows.
      await page.route("**/Key/Gets", async (route) => {
        if (!isProbe(route.request())) return route.continue();
        await route.fulfill({ json: { totalCount: 0, keys: [] } });
      });
      const counts = countKeyRequests(page);

      // The keys go to the empty module of this run, so the review has something to import.
      await reviewImport(page, writeImportFile(moduleName, `Hello ${Date.now()}`));
      await startReviewedImport(page);
      await expect(page.getByText("Importing translation keys", { exact: true })).toBeVisible();

      await expect.poll(() => counts.probes, { timeout: 360_000, intervals: [5_000] }).toBe(60);
      await expect(
        page.getByText("This import is taking longer than expected", { exact: true }),
      ).toBeVisible();
      await expect(
        page.getByText(
          "Your keys are still being processed. You can leave this page and return later.",
          { exact: true },
        ),
      ).toBeVisible();
      await page.waitForTimeout(60_000);
      expect(counts.probes).toBe(60);
      // Still delayed: only a notification ends it.
      await expect(
        page.getByText("This import is taking longer than expected", { exact: true }),
      ).toBeVisible();
    } finally {
      await page.unrouteAll({ behavior: "ignoreErrors" });
      await api.removeModule(moduleId);
    }
  });
});
