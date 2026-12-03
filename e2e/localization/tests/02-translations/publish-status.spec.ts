import { randomUUID } from "node:crypto";
import type { Page } from "@playwright/test";
import { test, expect } from "../../support/test-base";
import { BulkKeyApi } from "../../support/bulk-key-api";
import {
  identityCredentials,
  missingIdentityReason,
  openProjectRouteAs,
} from "../../support/identities";
import {
  openConfiguration,
  openModules,
  openTranslations,
} from "../../support/localization-helpers";
import { ConfigurationPage } from "../../support/pages/configuration.page";
import { ModulesPage } from "../../support/pages/modules.page";
import { TranslationsPage } from "../../support/pages/translations.page";
import {
  NEEDS_PUBLISH,
  NEEDS_PUBLISH_TOOLTIP,
  withPublishReminder,
} from "../../support/publish-status";

// SPEC19 §10: which Localization actions need "Publish Changes", and the pending indicator on the
// button. Runs in the suite's project against the deployed API, its worker and its real timeline.
// The fixture publishes every module once, so the status starts "clean" whatever earlier specs did.

const TIMELINE = "/Key/GetLocalizationTimeline";
const PUBLISH_WAIT_MS = 180_000;
// The status refetches at most once per 60 s; a mutation on Translations refetches it at once.
const STATUS_REFRESH_MS = 75_000;

type TimelineOperation = { operationId: string; logFrom: string; createDate: string };
type ApiLanguage = { languageCode: string; languageName: string; isDefault: boolean };

const isTimeline = (url: string) => url.includes(TIMELINE);

/** Direct API calls with the app's own base and headers. */
class PublishApi {
  constructor(readonly keys: BulkKeyApi) {}

  private get request() {
    return this.keys.page.request;
  }

  async languages(): Promise<ApiLanguage[]> {
    const response = await this.request.get(
      `${this.keys.base}/Language/GetLanguagesForCurrentTenant?_=${Date.now()}`,
      { headers: this.keys.headers },
    );
    expect(response.ok(), "list languages").toBe(true);
    return (await response.json()) as ApiLanguage[];
  }

  async saveKey(
    moduleId: string,
    keyName: string,
    culture: string,
    value: string,
    routes: string[] = [],
  ) {
    const response = await this.request.post(`${this.keys.base}/Key/SaveKeys`, {
      headers: this.keys.headers,
      data: [
        {
          keyName,
          moduleId,
          isNewKey: false,
          isPartiallyTranslated: false,
          routes,
          context: "",
          glossaryIds: [],
          resources: [{ culture, value, characterLength: value.length }],
        },
      ],
    });
    expect(response.ok(), `save ${keyName}: HTTP ${response.status()}`).toBe(true);
  }

  async latestPublish(): Promise<TimelineOperation | undefined> {
    const query = new URLSearchParams({ PageNumber: "1", PageSize: "1" });
    query.append("LogFromValues", "Published");
    query.append("LogFromValues", "PublishFailed");
    const response = await this.request.get(`${this.keys.base}${TIMELINE}?${query}`, {
      headers: this.keys.headers,
    });
    expect(response.ok(), "read the latest publish").toBe(true);
    return ((await response.json()) as { operations: TimelineOperation[] }).operations[0];
  }

  /** Publishes every module, as Publish Changes does, and waits for the new Published entry. */
  async publishAllAndWait() {
    const before = (await this.latestPublish())?.operationId;
    const response = await this.request.post(`${this.keys.base}/Key/GenerateUilmFile`, {
      headers: this.keys.headers,
      data: { guid: randomUUID() },
    });
    expect(response.ok(), "publish all modules").toBe(true);
    await this.waitForPublishAfter(before);
  }

  async waitForPublishAfter(operationId: string | undefined) {
    await expect
      .poll(
        async () => {
          const latest = await this.latestPublish();
          return latest && latest.operationId !== operationId ? latest.logFrom : "waiting";
        },
        { timeout: PUBLISH_WAIT_MS, intervals: [2_000, 5_000] },
      )
      .toBe("Published");
  }
}

/** Notes a step that could not run here, without skipping the rest of the test. */
const skipStep = (reason: string) =>
  test.info().annotations.push({ type: "skipped step", description: reason });

/** Counts the timeline requests a page sends while `action` runs, and a little after it. */
async function countTimelineRequests(page: Page, action: () => Promise<void>) {
  let count = 0;
  const listener = (request: { url(): string }) => {
    if (isTimeline(request.url())) count += 1;
  };
  page.on("request", listener);
  try {
    await action();
    await page.waitForLoadState("networkidle").catch(() => {});
  } finally {
    page.off("request", listener);
  }
  return count;
}

test.describe.configure({ mode: "serial" });

test("Publish status and needs-publish hints (SPEC19)", async ({ page, browser }) => {
  test.setTimeout(900_000);
  const translations = new TranslationsPage(page);
  const modules = new ModulesPage(page);
  const config = new ConfigurationPage(page);

  const api = new PublishApi(await BulkKeyApi.capture(page));
  const languages = await api.languages();
  const defaultLanguage = languages.find((language) => language.isDefault) ?? languages[0];
  const moduleName = `spec19-${Date.now()}`;
  const keyA = `spec19.a.${Date.now()}`;
  const keyB = `spec19.b.${Date.now()}`;
  const moduleId = await api.keys.createModule(moduleName);
  let addedFrench = false;

  try {
    await test.step("fixture: two keys, then one publish run to completion", async () => {
      await api.saveKey(moduleId, keyA, defaultLanguage.languageCode, "Alpha");
      await api.saveKey(moduleId, keyB, defaultLanguage.languageCode, "Beta");
      await api.publishAllAndWait();
    });

    await test.step("1: after a publish, no dot and 'All changes are published.' (H5, H12)", async () => {
      await openTranslations(page);
      await translations.openTranslationKeysTab();
      await translations.expectPublishStatus("clean");
      await expect(translations.publishStatusDot).toHaveCount(0);
      await translations.expectPublishStatusDescription(
        /^All changes are published\. Last published /,
      );
      await expect(page.getByRole("button", { name: "Publish Changes" })).toBeVisible();
    });

    await test.step("2: an inline edit reminds to publish and shows 'pending' without a reload (H3, H4, H7)", async () => {
      await translations.expandKey(keyA);
      await expect(page.getByText(NEEDS_PUBLISH, { exact: true }).first()).toBeVisible();
      await translations.inlineTranslation(defaultLanguage.languageName).fill("Alpha edited");
      await page.getByRole("button", { name: "Save changes" }).click();
      await expect(
        page.getByText(withPublishReminder("Language key updated successfully"), { exact: true }),
      ).toBeVisible({ timeout: 15_000 });
      await translations.expectPublishStatus("pending", STATUS_REFRESH_MS);
      await expect(translations.publishStatusDot).toBeVisible();
      await translations.expectPublishStatusDescription(/^Unpublished changes\. /);
    });

    await test.step("3: the row menu marks Delete and Translate; Edit Routes has no hint (H1, H2, H13)", async () => {
      await translations.expandKey(keyB);
      await page.getByRole("button", { name: `Actions for ${keyB}` }).click();
      for (const name of ["Translate", "Delete"]) {
        const item = page.getByRole("menuitem", { name, exact: true });
        await expect(item.getByText(NEEDS_PUBLISH, { exact: true })).toBeVisible();
      }
      await page
        .getByRole("menuitem", { name: "Delete", exact: true })
        .getByText(NEEDS_PUBLISH)
        .hover();
      await expect(page.getByRole("tooltip").getByText(NEEDS_PUBLISH_TOOLTIP)).toBeVisible();
      await page.keyboard.press("Escape");

      // The confirmation dialog carries the focusable hint.
      await page.getByRole("button", { name: `Actions for ${keyB}` }).click();
      await page.getByRole("menuitem", { name: "Delete", exact: true }).click();
      const dialog = page.getByRole("dialog", { name: "Delete language key?" });
      await dialog.getByText(NEEDS_PUBLISH, { exact: true }).focus();
      await expect(page.getByRole("tooltip").getByText(NEEDS_PUBLISH_TOOLTIP)).toBeVisible();
      await dialog.getByRole("button", { name: "Cancel" }).click();

      await page.getByText(keyB, { exact: true }).first().click();
      await page.getByRole("button", { name: "Edit Routes" }).click();
      const routes = page.getByRole("dialog", { name: "Edit Routes" });
      await expect(routes).toBeVisible();
      await expect(routes.getByText(NEEDS_PUBLISH, { exact: true })).toHaveCount(0);
      await page.keyboard.press("Escape");
    });

    await test.step("4: a teammate sees the pending change in another browser (H6)", async () => {
      if (!identityCredentials("readonly")) return skipStep(missingIdentityReason("readonly"));
      const other = await openProjectRouteAs(browser, "readonly", "services/language");
      try {
        await expect(other.page.getByRole("button", { name: "Publish Changes" })).toHaveAttribute(
          "data-publish-status",
          "pending",
          { timeout: 30_000 },
        );
      } finally {
        await other.context.close();
      }
    });

    await test.step("5: Publish shows 'publishing', then 'clean', announced once (H9, H10, H11)", async () => {
      await openTranslations(page);
      await translations.openTranslationKeysTab();
      await translations.expectPublishStatus("pending");
      const before = (await api.latestPublish())?.operationId;
      await translations.publishChanges();
      await translations.expectPublishStatus("publishing", 15_000);
      await expect(translations.publishButton).toBeDisabled();
      await expect(translations.publishStatusDot).toHaveClass(/animate-pulse/);
      await expect(translations.publishStatusLiveRegion).toHaveText("Publishing…");

      await api.waitForPublishAfter(before);
      await translations.expectPublishStatus("clean", 30_000);
      await expect(translations.publishButton).toBeEnabled();
      await expect(translations.publishStatusLiveRegion).toHaveText("All changes are published");
    });

    await test.step("6: a route-only save is not a change to publish (C3)", async () => {
      await api.saveKey(moduleId, keyA, defaultLanguage.languageCode, "Alpha edited", ["/spec19"]);
      await page.reload();
      await translations.openTranslationKeysTab();
      await translations.expectPublishStatus("clean");
    });

    await test.step("7: adding a language needs a publish; the marker shows 'pending' (H1, H8, H10)", async () => {
      if (languages.some((language) => language.languageCode === "fr-FR")) {
        return skipStep("fr-FR is already a language of this project.");
      }
      await openConfiguration(page);
      await config.openNewLanguageDialog();
      const dialog = page.getByRole("dialog", { name: "New Language" });
      await expect(dialog.getByText(NEEDS_PUBLISH, { exact: true })).toBeVisible();
      await config.selectLanguage("French");
      await config.saveNewLanguage();
      await config.waitForLanguageResult("French");
      addedFrench = true;

      await openTranslations(page);
      await translations.openTranslationKeysTab();
      await translations.expectPublishStatus("pending");
      const before = (await api.latestPublish())?.operationId;
      await translations.publishChanges();
      await api.waitForPublishAfter(before);
      await translations.expectPublishStatus("clean", 30_000);
    });

    await test.step("8: request budgets and a failing status (C10, C11, C1)", async () => {
      await openModules(page);
      const onTranslations = await countTimelineRequests(page, async () => {
        await openTranslations(page);
        await translations.openTranslationKeysTab();
        await translations.expectPublishStatus("clean");
      });
      expect(onTranslations, "status requests when Translations opens").toBeLessThanOrEqual(2);

      for (const open of [openModules, openConfiguration]) {
        const count = await countTimelineRequests(page, async () => {
          await open(page);
        });
        expect(count, "status requests on another Localization page").toBe(0);
      }

      await page.route(`**${TIMELINE}*`, (route) => route.fulfill({ status: 500, body: "{}" }));
      try {
        await openTranslations(page);
        await translations.openTranslationKeysTab();
        await translations.expectPublishStatus("unknown");
        await expect(translations.publishStatusDot).toHaveCount(0);
        await translations.publishButton.click();
        await expect(page.getByRole("dialog", { name: "Publish changes?" })).toBeVisible();
        await page.keyboard.press("Escape");
      } finally {
        await page.unroute(`**${TIMELINE}*`);
      }
    });

    await test.step("9: a failed publish request keeps the error toast and never shows 'publishing' (C6)", async () => {
      await openTranslations(page);
      await translations.openTranslationKeysTab();
      await translations.expectPublishStatus("clean");
      await page.route("**/Key/GenerateUilmFile*", (route) =>
        route.fulfill({ status: 500, body: "{}" }),
      );
      try {
        const request = page.waitForRequest((r) => r.url().includes("/Key/GenerateUilmFile"));
        await translations.publishChanges();
        await request;
        await expect(page.getByText("Error", { exact: true }).first()).toBeVisible({
          timeout: 15_000,
        });
        await expect(translations.publishButton).not.toHaveAttribute(
          "data-publish-status",
          "publishing",
        );
        await expect(translations.publishButton.locator(".animate-spin")).toHaveCount(0);
      } finally {
        await page.unroute("**/Key/GenerateUilmFile*");
      }
    });

    await test.step("10: screenshots of the states (§4, C15)", async () => {
      if (!process.env.E2E_VISUAL) return skipStep("Set E2E_VISUAL=1 to capture SPEC19 evidence.");
      for (const viewport of [
        { width: 1440, height: 900 },
        { width: 390, height: 844 },
      ]) {
        await page.setViewportSize(viewport);
        for (const colorScheme of ["light", "dark"] as const) {
          await page.emulateMedia({ colorScheme });
          await openTranslations(page);
          await translations.openTranslationKeysTab();
          await page.screenshot({
            path: test.info().outputPath(`spec19-header-${viewport.width}-${colorScheme}.png`),
          });
        }
      }
      await page.evaluate(() => document.documentElement.setAttribute("dir", "rtl"));
      await page.screenshot({ path: test.info().outputPath("spec19-header-rtl.png") });
    });

    await test.step("modules: the row menu marks Edit and Delete, and the delete dialog (H1)", async () => {
      await openModules(page);
      await modules.searchModules(moduleName);
      await modules.openRowMenu(moduleName);
      for (const name of ["Edit", "Delete"] as const) {
        await expect(
          modules.rowMenuItem(name).getByText(NEEDS_PUBLISH, { exact: true }),
        ).toBeVisible();
      }
      await expect(modules.rowMenuItem("Tag glossary").getByText(NEEDS_PUBLISH)).toHaveCount(0);
      await page.keyboard.press("Escape");
      await modules.openDeleteModuleDialog(moduleName);
      await expect(
        modules.deleteModuleDialog.getByText(NEEDS_PUBLISH, { exact: true }),
      ).toBeVisible();
      await page.keyboard.press("Escape");
    });
  } finally {
    await api.keys.removeModule(moduleId).catch(() => {});
    if (addedFrench) {
      await openConfiguration(page).catch(() => {});
      await config.openDeleteDialog("French").catch(() => {});
      await config.confirmDeleteLanguage().catch(() => {});
    }
  }
});
