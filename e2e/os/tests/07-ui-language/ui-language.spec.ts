import { expect, type Page } from "@playwright/test";
import { test } from "../../../support/test-base";
import { openOsDashboard, openSecretManagement } from "../../../support/os-helpers";

/**
 * SPEC14: the UI language drives `<html dir>`, dates and numbers.
 *
 * i18n is mocked so the run is reproducible: the project offers English, Deutsch and Arabic, and no text is
 * published, so every language shows the bundled English and only direction and date locale change. The mocks
 * prove the app against the genesis engine contract, not the localization service's publishing.
 *
 * Covered here: <html dir> on switch and before first render (H12, H13, C8, C15) and dates in the UI language
 * (H6, H8). The label refresh of Security & performance, Graph analytics, trace stories and workflow nodes
 * (H1-H5) and the plural sentences (H9-H11) are covered by component tests next to each component.
 *
 * Cleanup: the language is switched back to English, so the shared account's cookie is left on "en".
 */

const LANGUAGES = [
  { languageName: "English", languageCode: "en-US", isDefault: true },
  { languageName: "Deutsch", languageCode: "de-DE", isDefault: false },
  { languageName: "العربية", languageCode: "ar-SA", isDefault: false },
];

async function mockI18n(page: Page) {
  await page.route("**/api/Language/Gets*", (route) =>
    route.fulfill({
      status: 200,
      contentType: "application/json",
      body: JSON.stringify(LANGUAGES),
    }),
  );
  // No published text: every language falls back to the bundled English, so only direction and locale change.
  await page.route("**/api/Key/GetUilmFile*", (route) => route.fulfill({ status: 404, body: "" }));
}

async function clearRemoteCache(page: Page) {
  await page.addInitScript(() => {
    try {
      window.localStorage.clear();
    } catch {
      // A blocked storage just means there is no cached copy to clear.
    }
  });
}

/**
 * Switches language through the genesis LanguageSelector ("Change language"). Its entries are Radix
 * DropdownMenuRadioItems, whose role is "menuitemradio" (not "menuitem").
 */
async function switchLanguage(page: Page, name: RegExp) {
  await page.getByRole("button", { name: "Change language" }).click();
  await page.getByRole("menuitemradio", { name }).first().click();
}

const documentDir = (page: Page) =>
  page.evaluate(() => document.documentElement.getAttribute("dir"));

test.describe("UI language", () => {
  test.beforeEach(async ({ page }) => {
    await clearRemoteCache(page);
    await mockI18n(page);
  });

  test.afterEach(async ({ page }) => {
    // Leave the shared account on English.
    if ((await documentDir(page).catch(() => null)) !== null) {
      await switchLanguage(page, /^English$/).catch(() => undefined);
    }
  });

  test("<html dir> follows the UI language, also before the first render (H12, H13, C15)", async ({
    page,
  }) => {
    test.setTimeout(180_000);
    await openOsDashboard(page);

    await test.step("English is left-to-right", async () => {
      expect(await documentDir(page)).toBe("ltr");
    });

    await test.step("Arabic switches the document to right-to-left", async () => {
      await switchLanguage(page, /العربية/);
      await expect.poll(() => documentDir(page)).toBe("rtl");
      await page.screenshot({ path: test.info().outputPath("rtl-shell.png"), fullPage: true });
    });

    await test.step("A reload applies rtl before the app renders", async () => {
      await page.addInitScript(() => {
        document.addEventListener("DOMContentLoaded", () => {
          (
            window as unknown as { __dirAtDomContentLoaded?: string | null }
          ).__dirAtDomContentLoaded = document.documentElement.getAttribute("dir");
        });
      });
      await page.reload({ waitUntil: "domcontentloaded" });
      const dirAtLoad = await page.evaluate(
        () =>
          (window as unknown as { __dirAtDomContentLoaded?: string | null })
            .__dirAtDomContentLoaded,
      );
      expect(dirAtLoad).toBe("rtl");
    });

    await test.step("Back to English is left-to-right again", async () => {
      await switchLanguage(page, /^English$/);
      await expect.poll(() => documentDir(page)).toBe("ltr");
    });
  });

  test("an unknown stored language keeps the document left-to-right (C8)", async ({
    page,
    context,
    baseURL,
  }) => {
    test.setTimeout(120_000);
    await openOsDashboard(page);

    const host = new URL(baseURL ?? page.url()).hostname;
    const cookies = await context.cookies();
    const settings = cookies.find((c) => c.name === "app-settings-storage");
    test.skip(!settings, "The app-settings-storage cookie is not set in this environment.");

    const stored = JSON.parse(decodeURIComponent(settings!.value)) as {
      state?: { settings?: Record<string, unknown> };
    };
    if (stored.state?.settings) stored.state.settings.language = "zz";
    await context.addCookies([
      {
        ...settings!,
        domain: settings!.domain || host,
        value: encodeURIComponent(JSON.stringify(stored)),
      },
    ]);
    try {
      await page.reload({ waitUntil: "domcontentloaded" });
      await expect.poll(() => documentDir(page)).toBe("ltr");
    } finally {
      // The selector cannot undo "zz": the shown language is already English, so choosing English changes
      // nothing. Put the original cookie back instead.
      await context.addCookies([{ ...settings!, domain: settings!.domain || host }]);
    }
  });

  test("dates on Secrets and OIDC follow the UI language (H6, H8)", async ({ page }) => {
    test.setTimeout(180_000);

    await openSecretManagement(page, "oidc", "OIDC");
    const englishDate = page.getByText(/\b\d{2} [A-Z][a-z]{2} \d{4}\b/).first();
    test.skip(
      !(await englishDate.isVisible({ timeout: 10_000 }).catch(() => false)),
      "No OIDC client with a created date.",
    );
    const english = (await englishDate.textContent())?.trim() ?? "";

    await switchLanguage(page, /Deutsch/);

    // The same created date, now with a German month abbreviation and no reload.
    await expect.poll(async () => page.getByText(english, { exact: true }).count()).toBe(0);
    await expect(page.getByText(/\d{2}\.\s?\S+\.?\s\d{4}/).first()).toBeVisible();
  });
});
