import type { Page } from "@playwright/test";
import { test, expect } from "../../support/test-base";
import { BulkKeyApi } from "../../support/bulk-key-api";
import {
  KeyDetailsPage,
  LocalizationApi,
  TranslationsPage,
  type ApiKey,
  type ProjectLanguage,
} from "../../support/pages/translations.page";
import { e2eBaseUrl } from "../../support/env";

/**
 * #347 (story #341): Translate All and bulk translate send their keys in batches of 20 per AI call.
 * Runs on dev after merge, with glossary enforcement on and the real localization worker. AI output is
 * not deterministic, so this asserts outcomes, not wording. Batching itself and the negative cases
 * (filter, bad JSON, index errors, outages, budget) are proven by the server unit tests.
 */

const KEY_COUNT = 23;
const PLACEHOLDER_INDEX = 7;
const CONTEXT_INDEX = 11;

type TranslateEventLog = { __e2eBatchEvents?: { at: number; detail: string }[] };

/** Records every `translate-all` notification the app receives; applies from the next navigation on. */
async function recordTranslateEvents(page: Page) {
  await page.addInitScript(() => {
    const log = window as unknown as TranslateEventLog;
    log.__e2eBatchEvents = [];
    window.addEventListener("translate-all", (event) => {
      const { detail } = event as CustomEvent;
      let text = "";
      try {
        text = typeof detail === "string" ? detail : JSON.stringify(detail);
      } catch {
        // An unserializable detail still counts as an event.
      }
      log.__e2eBatchEvents?.push({ at: Date.now(), detail: text });
    });
  });
}

/** Waits for a `translate-all` event received at or after `since` that `matches`; returns its detail. */
async function waitForTranslateEvent(
  page: Page,
  since: number,
  timeout: number,
  matches: (detail: string) => boolean,
) {
  let found: string | undefined;
  await expect
    .poll(
      async () => {
        const events = await page.evaluate(
          () => (window as unknown as TranslateEventLog).__e2eBatchEvents ?? [],
        );
        found = events.find((event) => event.at >= since && matches(event.detail))?.detail;
        return found !== undefined;
      },
      { timeout, intervals: [2_000] },
    )
    .toBe(true);
  return found!;
}

const isBulkTranslateEvent = (detail: string) =>
  detail.includes("Translate Key") || !detail.includes("Translate All");
const isTranslateAllEvent = (detail: string) =>
  detail.includes("Translate All") || !detail.includes("Translate Key");

/** H12: a completion that left keys untranslated says so in its description. */
function expectNothingLeftUntranslated(detail: string) {
  expect(detail, "the completion reports no key left untranslated").not.toContain(
    "could not be fully translated",
  );
  const count = /NotTranslatedCount\\*"?\s*:\s*(\d+)/.exec(detail)?.[1];
  if (count !== undefined) expect(Number(count), "NotTranslatedCount").toBe(0);
}

const keyName = (moduleName: string, index: number) =>
  `${moduleName}-${String(index).padStart(2, "0")}`;

const valueOf = (key: ApiKey, culture: string) =>
  key.resources?.find((resource) => resource.culture === culture)?.value ?? "";

/** Every key of the module, read through Key/Gets. */
async function moduleKeys(api: LocalizationApi, moduleId: string) {
  return api.listKeys(moduleId, 100);
}

/** Polls Key/Gets until every listed key has a value in every target language. */
async function expectAllTranslated(
  api: LocalizationApi,
  moduleId: string,
  targets: ProjectLanguage[],
  timeout: number,
) {
  await expect
    .poll(
      async () => {
        const keys = await moduleKeys(api, moduleId);
        return keys.filter((key) =>
          targets.some((target) => valueOf(key, target.languageCode).trim() === ""),
        ).length;
      },
      { timeout, intervals: [5_000], message: "keys still missing a translation" },
    )
    .toBe(0);
}

test.describe("#347 batched auto-translation", () => {
  test("bulk translate, Translate All and single-key translate fill every language", async ({
    page,
  }) => {
    test.setTimeout(1_800_000);
    const api = await LocalizationApi.capture(page);
    const bulk = await BulkKeyApi.capture(page);
    await recordTranslateEvents(page);

    const languages = await api.languages();
    const source = languages.find((language) => language.isDefault) ?? languages[0];
    const targets = languages.filter((language) => language.languageCode !== source?.languageCode);
    expect(source, "the test project needs a default language").toBeTruthy();
    expect(
      targets.length,
      "precondition: the test project needs at least one language besides the default",
    ).toBeGreaterThan(0);

    const moduleName = `e2e-batch-341-${Date.now()}`;
    const moduleId = await api.createModule(moduleName);

    try {
      // Setup: 23 keys with a value in the default language only; one with a placeholder, one with context.
      for (let index = 1; index <= KEY_COUNT; index += 1) {
        await api.createKey({
          keyName: keyName(moduleName, index),
          moduleId,
          culture: source.languageCode,
          value:
            index === PLACEHOLDER_INDEX
              ? "{{count}} files were uploaded"
              : `Open the report number ${index}`,
          context: index === CONTEXT_INDEX ? "Button label on the report toolbar" : undefined,
        });
      }
      expect(await moduleKeys(api, moduleId)).toHaveLength(KEY_COUNT);

      await test.step("1. Bulk translate of 23 selected keys completes (H2, H12)", async () => {
        await page.reload();
        const translations = new TranslationsPage(page);
        await translations.expectPageLoaded();
        await translations.openModulesFilter();
        await translations.selectModuleFilterOption(moduleName);
        await translations.closeFilterPopover();
        await translations.openPageSizeOptions();
        const allOption = `All (${KEY_COUNT})`;
        await expect(page.getByRole("option", { name: allOption })).toBeVisible({
          timeout: 30_000,
        });
        await translations.choosePageSizeOption(allOption);
        await page.getByRole("checkbox", { name: /^Select all loaded/ }).check();

        const started = Date.now();
        const accepted = page.waitForResponse((r) => /\/Key\/TranslateKeys(\?|$)/.test(r.url()));
        await page.getByRole("button", { name: "Translate", exact: true }).click();
        await page
          .getByRole("dialog", { name: "Auto-translate selected keys?" })
          .getByRole("button", { name: "Translate", exact: true })
          .click();
        expect((await accepted).ok(), "bulk translate is accepted").toBe(true);
        // H12: the completion notification arrives once for the whole selection, with nothing left over.
        const detail = await waitForTranslateEvent(page, started, 600_000, isBulkTranslateEvent);
        expectNothingLeftUntranslated(detail);
      });

      await test.step("2. Every key has every language and keeps its placeholder (H7, H10, H12)", async () => {
        // H7: each answer landed on its own key, so every key is filled in every non-default language.
        await expectAllTranslated(api, moduleId, targets, 120_000);
        const keys = await moduleKeys(api, moduleId);
        expect(keys).toHaveLength(KEY_COUNT);
        const placeholderKey = keys.find(
          (key) => key.keyName === keyName(moduleName, PLACEHOLDER_INDEX),
        );
        expect(placeholderKey, "the placeholder key is listed").toBeTruthy();
        for (const target of targets) {
          // H10: an answer that dropped the placeholder is never stored.
          expect(valueOf(placeholderKey!, target.languageCode), target.languageCode).toContain(
            "{{count}}",
          );
        }
      });

      await test.step("3. Translate All refills cleared values and loses no other value (H1, H12)", async () => {
        const target = targets[0];
        const before = await moduleKeys(api, moduleId);
        const cleared = before.slice(0, 3);
        for (const key of cleared) {
          await api.updateKey(key, {
            resources: (key.resources ?? []).map((resource) =>
              resource.culture === target.languageCode ? { ...resource, value: "" } : resource,
            ),
          });
        }
        const clearedIds = new Set(cleared.map((key) => key.itemId));
        const kept = new Map(
          before
            .filter((key) => !clearedIds.has(key.itemId))
            .map((key) => [
              key.itemId,
              targets.map((language) => valueOf(key, language.languageCode)),
            ]),
        );

        const started = Date.now();
        const response = await api.translateAll({
          defaultLanguage: source.languageCode,
          moduleId,
        });
        expect(response.ok(), `Translate All: HTTP ${response.status()}`).toBe(true);
        const detail = await waitForTranslateEvent(page, started, 600_000, isTranslateAllEvent);
        expectNothingLeftUntranslated(detail);

        // H1: the cleared values are filled again.
        await expectAllTranslated(api, moduleId, targets, 120_000);
        const after = await moduleKeys(api, moduleId);
        for (const key of after.filter((k) => clearedIds.has(k.itemId))) {
          expect(valueOf(key, target.languageCode).trim(), key.keyName).not.toBe("");
        }
        // H12: no other stored value was lost or overwritten.
        for (const key of after.filter((k) => !clearedIds.has(k.itemId))) {
          expect(
            targets.map((language) => valueOf(key, language.languageCode)),
            key.keyName,
          ).toEqual(kept.get(key.itemId));
        }
      });

      await test.step("4. Translating one key from its details page completes as before (C15)", async () => {
        const target = targets[0];
        const key = (await moduleKeys(api, moduleId)).find(
          (k) => k.keyName === keyName(moduleName, CONTEXT_INDEX),
        );
        expect(key, "the context key is listed").toBeTruthy();
        await api.updateKey(key!, {
          resources: (key!.resources ?? []).map((resource) =>
            resource.culture === target.languageCode ? { ...resource, value: "" } : resource,
          ),
        });

        await new KeyDetailsPage(page).navigateTo(key!.itemId, e2eBaseUrl());
        await page
          .getByRole("button")
          .filter({ has: page.locator(".lucide-ellipsis-vertical") })
          .click();
        await page.getByText("Auto-translate", { exact: true }).click();
        await page.getByRole("button", { name: "Yes" }).click();

        await expect
          .poll(
            async () => {
              const stored = (await moduleKeys(api, moduleId)).find(
                (k) => k.itemId === key!.itemId,
              );
              return stored ? valueOf(stored, target.languageCode).trim() !== "" : false;
            },
            { timeout: 180_000, intervals: [5_000], message: "the key is translated again" },
          )
          .toBe(true);
      });
    } finally {
      // Cleanup also when a step failed: the module and its keys.
      await bulk.removeModule(moduleId);
    }
  });
});
