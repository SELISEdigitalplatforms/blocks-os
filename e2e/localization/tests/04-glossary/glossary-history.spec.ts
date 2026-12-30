import type { Locator, Page } from "@playwright/test";
import { test, expect } from "../../support/test-base";
import { LocalizationApi } from "../../support/pages/translations.page";
import { openProjectRoute } from "../../support/localization-helpers";
import {
  identityCredentials,
  missingIdentityReason,
  openProjectRouteAs,
} from "../../support/identities";

/**
 * SPEC41 §10: the glossary history console UI against a deployed environment (SPEC40 and SPEC41 both deployed).
 * Account A is the main e2e account (`glossary::manage`); account B is the `readonly` identity (no `glossary::save`).
 * Fixtures are prefixed `e2e-hist-ui-<timestamp>` and deleted afterwards; their history entries stay by design.
 */

const stamp = `${Date.now()}`;
const names = {
  workspace: `e2e-hist-ui-Workspace ${stamp}`,
  old: `e2e-hist-ui-Old ${stamp}`,
};

const historyRows = (page: Page): Locator =>
  page.getByRole("list", { name: "Change history" }).getByRole("listitem");

const isHistoryRequest = (url: string, glossaryId?: string) =>
  url.includes("/Glossary/History") && (!glossaryId || url.includes(`GlossaryId=${glossaryId}`));

test.describe.serial("Glossary history (SPEC41)", () => {
  let api: LocalizationApi;
  let target = "";
  const ids = { workspace: "", old: "" };

  test.beforeAll(async ({ browser }) => {
    const page = await browser.newPage();
    try {
      api = await LocalizationApi.capture(page);
      const languages = await api.languages();
      target =
        languages.find((language) => language.languageCode === "de-DE")?.languageCode ??
        languages.find((language) => !language.isDefault)?.languageCode ??
        "";
      test.skip(!target, "The shared project needs a language besides the default one.");

      // Draft with German "Arbeitsplatz" → saved with "Arbeitsbereich" → approved by A: three entries.
      ids.workspace = await api.createGlossary({
        name: names.workspace,
        isGlobal: true,
        rule: "translate",
        status: "draft",
        translations: [{ language: target, value: "Arbeitsplatz", forbiddenValues: [] }],
      });
      await api.updateGlossary(ids.workspace, {
        translations: [{ language: target, value: "Arbeitsbereich", forbiddenValues: [] }],
      });
      await api.updateGlossary(ids.workspace, { status: "approved" });
      ids.old = await api.createGlossary({ name: names.old, isGlobal: true, rule: "keep" });
    } finally {
      await page.close();
    }
  });

  test.afterAll(async () => {
    for (const id of Object.values(ids)) {
      if (id) await api.deleteGlossary(id).catch(() => undefined);
    }
  });

  test("1–3: the History card, its changes dialog, the approval line, the filter and a restore (H1–H8, C2)", async ({
    page,
  }) => {
    const historyCalls: string[] = [];
    page.on("request", (request) => {
      if (isHistoryRequest(request.url(), ids.workspace)) historyCalls.push(request.url());
    });
    await openProjectRoute(page, `services/glossary/${ids.workspace}`);

    await test.step("1: three entries, and the translation change in the dialog (H1–H3)", async () => {
      await expect(historyRows(page)).toHaveCount(3, { timeout: 20_000 });
      expect(historyCalls).toHaveLength(1);
      expect(historyCalls[0]).toContain("PageNumber=0");
      expect(historyCalls[0]).toContain("PageSize=20");

      await historyRows(page).nth(1).getByRole("button", { name: "View changes" }).click();
      const dialog = page.getByRole("dialog");
      const row = dialog.getByRole("row").filter({ hasText: "translation" });
      await expect(row).toContainText("Arbeitsplatz");
      await expect(row).toContainText("Arbeitsbereich");
      await page.keyboard.press("Escape");
      await expect(dialog).toBeHidden();
    });

    await test.step("2: Approved by A, and 'Status changes only' leaves two entries (H4–H6)", async () => {
      await expect(page.getByText(/^Approved by .+ on .+$/)).toBeVisible();
      await page.getByLabel("Status changes only").click();
      await expect(historyRows(page)).toHaveCount(2);
      await expect(historyRows(page).first()).toContainText("changed to");
      await page.getByLabel("Status changes only").click();
      await expect(historyRows(page)).toHaveCount(3);
    });

    await test.step("3: restoring the Arbeitsplatz version (H7, H8, C2)", async () => {
      await expect(historyRows(page).first()).toContainText("Current version");
      await historyRows(page).last().getByRole("button", { name: "Restore this version" }).click();
      await page.getByRole("dialog").getByRole("button", { name: "Restore", exact: true }).click();
      await expect(
        page.getByText("The term was restored to the selected version.").first(),
      ).toBeVisible({
        timeout: 20_000,
      });
      await expect(page.getByRole("cell", { name: /Arbeitsplatz/ }).first()).toBeVisible();
      await expect(historyRows(page).first()).toContainText("Restored");
      await expect(historyRows(page).first()).toContainText("Current version");
    });
  });

  test("4: a restore on a stale page shows the conflict message with Reload (C3)", async ({
    page,
  }) => {
    await openProjectRoute(page, `services/glossary/${ids.workspace}`);
    await expect(historyRows(page).first()).toBeVisible({ timeout: 20_000 });

    // Someone else saves the term after this page loaded.
    await api.updateGlossary(ids.workspace, { context: `changed elsewhere ${Date.now()}` });

    await historyRows(page).last().getByRole("button", { name: "Restore this version" }).click();
    await page.getByRole("dialog").getByRole("button", { name: "Restore", exact: true }).click();
    const conflict = page.getByText(/changed by someone else/).first();
    await expect(conflict).toBeVisible({ timeout: 20_000 });
    await page.getByRole("button", { name: "Reload latest" }).click();
    await expect(page.getByText(/changed by someone else/)).toHaveCount(0);
  });

  test("5: a member without glossary::manage sees the history but no Restore (C1)", async ({
    browser,
  }) => {
    test.skip(!identityCredentials("readonly"), missingIdentityReason("readonly"));
    const { context, page } = await openProjectRouteAs(
      browser,
      "readonly",
      `services/glossary/${ids.workspace}`,
    );
    try {
      await expect(historyRows(page).first()).toBeVisible({ timeout: 20_000 });
      await expect(page.getByRole("button", { name: "Restore this version" })).toHaveCount(0);
      await historyRows(page).first().getByRole("button", { name: "View changes" }).click();
      await expect(page.getByRole("dialog")).toBeVisible();
    } finally {
      await context.close();
    }
  });

  test("6: the project page shows a deleted term, filters by action and opens live terms (H10–H13, C11)", async ({
    page,
  }) => {
    await api.deleteGlossary(ids.old);
    ids.old = "";

    await openProjectRoute(page, "services/glossary");
    const byIdsCalls: string[] = [];
    const glossaryPages: string[] = [];
    page.on("request", (request) => {
      const url = request.url();
      if (url.includes("/Glossary/GetByIds")) byIdsCalls.push(url);
      if (url.includes("/Glossary/Gets")) glossaryPages.push(url);
    });
    await page.getByRole("link", { name: "History", exact: true }).first().click();
    await expect(page.getByRole("heading", { name: "Glossary history" })).toBeVisible();

    await page.getByRole("button", { name: /^Action:/ }).click();
    await page.getByRole("menuitemcheckbox", { name: "Deleted" }).click();
    await page.keyboard.press("Escape");
    const deletedRow = page.getByRole("row").filter({ hasText: names.old });
    await expect(deletedRow).toBeVisible({ timeout: 20_000 });
    await expect(deletedRow.getByText("Deleted", { exact: true }).first()).toBeVisible();
    await expect(deletedRow.getByRole("link")).toHaveCount(0);
    // One GetByIds per page shown (the unfiltered page, then the filtered one), never the whole glossary (C11).
    expect(byIdsCalls.length).toBeLessThanOrEqual(2);
    expect(glossaryPages).toHaveLength(0);

    await page.getByRole("button", { name: "Reset" }).click();
    const liveRow = page.getByRole("row").filter({ hasText: names.workspace }).first();
    await liveRow.focus();
    await page.keyboard.press("Enter");
    await expect(page).toHaveURL(new RegExp(`services/glossary/${ids.workspace}$`));
  });

  test("7: keyboard only, and 390×844 without horizontal scrolling (C12, C13)", async ({
    page,
  }) => {
    await openProjectRoute(page, `services/glossary/${ids.workspace}`);
    await expect(historyRows(page).first()).toBeVisible({ timeout: 20_000 });

    const viewChanges = historyRows(page).first().getByRole("button", { name: "View changes" });
    await viewChanges.focus();
    await page.keyboard.press("Enter");
    await expect(page.getByRole("dialog")).toBeVisible();
    await page.keyboard.press("Escape");
    await expect(page.getByRole("dialog")).toBeHidden();
    await expect(viewChanges).toBeFocused();

    await page.setViewportSize({ width: 390, height: 844 });
    const box = await viewChanges.boundingBox();
    const rowBox = await historyRows(page).first().boundingBox();
    expect(box && rowBox && box.width).toBeGreaterThan((rowBox?.width ?? 0) * 0.8);
    const overflow = await page.evaluate(
      () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
    );
    expect(overflow).toBeLessThanOrEqual(0);
  });

  test("8: /services/glossary/history opens the page directly (C14)", async ({ page }) => {
    await openProjectRoute(page, "services/glossary/history");
    await expect(page.getByRole("heading", { name: "Glossary history" })).toBeVisible();
    await expect(page.getByText("Glossary item not found.")).toHaveCount(0);
  });

  test("performance: one extra History call per term page, and its LCP (C10, section 5)", async ({
    page,
  }) => {
    const runs: { lcp: number; historyCalls: number }[] = [];
    for (let run = 0; run < 5; run++) {
      let historyCalls = 0;
      const count = (request: { url: () => string }) => {
        if (isHistoryRequest(request.url(), ids.workspace)) historyCalls += 1;
      };
      page.on("request", count);
      await openProjectRoute(page, `services/glossary/${ids.workspace}`);
      await expect(historyRows(page).first()).toBeVisible({ timeout: 20_000 });
      const lcp = await page.evaluate(
        () =>
          new Promise<number>((resolve) => {
            new PerformanceObserver((list) => {
              const entries = list.getEntries();
              resolve(entries[entries.length - 1]?.startTime ?? 0);
            }).observe({ type: "largest-contentful-paint", buffered: true });
            setTimeout(() => resolve(0), 3_000);
          }),
      );
      page.off("request", count);
      runs.push({ lcp, historyCalls });
    }
    test.info().annotations.push({
      type: "glossary-history-term-page",
      description: JSON.stringify(runs),
    });
    for (const { historyCalls } of runs) expect(historyCalls).toBe(1);
  });
});
