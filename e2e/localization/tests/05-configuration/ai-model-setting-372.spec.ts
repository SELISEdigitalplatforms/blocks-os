import type { Request } from "@playwright/test";
import { test, expect } from "../../support/test-base";
import { ConfigurationPage } from "../../support/pages/configuration.page";
import { lastRequestWhile, openConfiguration } from "../../support/localization-helpers";

// Story #372, spec #375 §10: the per-project AI model setting is built but hidden while
// Areas:Localization:Ai:ModelSelectionEnabled is false (every environment, dev included). The
// flag-on behaviour cannot be produced on dev and is covered by the unit and component tests.

const MODEL_ID = "f33b30ce-87e0-41fd-b88c-4914af0ea383";
const isAiSettingUrl = (url: string) =>
  /\/api\/localization\/Assistant\/(Models|Settings)(\?|$)/i.test(url);
const isLanguageListUrl = (url: string) =>
  /\/Language\/GetLanguagesForCurrentTenant(\?|$)/.test(url);

test.describe("AI model setting is hidden while selection is off (#375)", () => {
  test("no card, no request, and 404 from all three endpoints", async ({ page }) => {
    test.setTimeout(180_000);
    const aiRequests: string[] = [];
    const recordAiRequests = (request: Request) => {
      if (isAiSettingUrl(request.url())) aiRequests.push(`${request.method()} ${request.url()}`);
    };
    page.on("request", recordAiRequests);

    // The app's own language-list request gives the API base and the headers the app sends.
    const languageList = await lastRequestWhile(
      page,
      (request) => isLanguageListUrl(request.url()) && request.method() === "GET",
      () => openConfiguration(page),
    );
    const config = new ConfigurationPage(page);

    await test.step("The deployed console carries this change (H9: the flag is served as false)", async () => {
      // A route that does not exist also answers 404; the served token shows the new build is live.
      const runtimeConfig = await page.request.get(
        new URL("/runtime-config.js", page.url()).toString(),
      );
      expect(runtimeConfig.ok(), "runtime-config.js").toBe(true);
      expect(await runtimeConfig.text()).toContain(
        'BLOCKS_LOCALIZATION_AI_MODEL_SELECTION: "false"',
      );
    });

    await test.step("Step 1 (C3): Configure loads with its cards and without the AI translation card", async () => {
      await config.expectPageLoaded();
      await config.expectLanguagesSectionVisible();
      await config.expectWebhooksSectionVisible();
      await expect(page.getByText("AI translation", { exact: true })).toHaveCount(0);
    });

    await test.step("Step 2 (C3): the page sends no request to Assistant/Models or Assistant/Settings", async () => {
      // Let late queries settle. Dev never goes network-idle (live updates reconnect), so cap the wait.
      await page.waitForLoadState("networkidle", { timeout: 10_000 }).catch(() => undefined);
      page.off("request", recordAiRequests);
      expect(aiRequests, "requests to the AI model endpoints").toEqual([]);
    });

    const base = languageList.url().replace(/\/Language\/GetLanguagesForCurrentTenant(\?.*)?$/, "");
    const headers = Object.fromEntries(
      Object.entries(await languageList.allHeaders()).filter(
        ([name]) =>
          !name.startsWith(":") &&
          !["content-length", "host", "cookie", "connection", "accept-encoding"].includes(
            name.toLowerCase(),
          ),
      ),
    );

    await test.step("Step 3 (C1): GET Assistant/Models and GET Assistant/Settings answer 404", async () => {
      const models = await page.request.get(`${base}/Assistant/Models`, { headers });
      expect(models.status(), "GET Assistant/Models").toBe(404);
      const settings = await page.request.get(`${base}/Assistant/Settings`, { headers });
      expect(settings.status(), "GET Assistant/Settings").toBe(404);
    });

    await test.step("Step 4 (C1): POST Assistant/Settings answers 404 before the permission check", async () => {
      // The test account has no savesettings permission: a 404 (not 403) shows the flag is checked first.
      const save = await page.request.post(`${base}/Assistant/Settings`, {
        headers,
        data: { modelId: MODEL_ID },
      });
      expect(save.status(), "POST Assistant/Settings").toBe(404);
    });

    // Step 5: no cleanup; nothing is written.
  });
});
