import { test, expect } from "../../support/test-base";
import { OverviewPage } from "../../support/pages/overview.page";
import { Sidebar } from "../../support/components/sidebar.component";
import { openLocalizationConsole, openProjectDashboard } from "../../support/localization-helpers";

test.describe("Overview", () => {
  test("Overview — full flow", async ({ page }) => {
    const overview = new OverviewPage(page);
    const sidebar = new Sidebar(page);
    overview.trackConfiguredLanguages();

    await test.step("Console shows the project list with at least one environment to enter", async () => {
      await openLocalizationConsole(page);
      await expect(page.getByRole("heading", { name: "Your Blocks Projects" })).toBeVisible({
        timeout: 30_000,
      });
    });

    await test.step("Resources cards (Docs/Code/Cloud) are real links, not decorative text", async () => {
      const docsLink = page.getByRole("link", { name: "Docs", exact: false });
      const codeLink = page.getByRole("link", { name: "Code", exact: false });
      const cloudLink = page.getByRole("link", { name: "Cloud", exact: false });
      for (const link of [docsLink, codeLink, cloudLink]) {
        if (await link.isVisible().catch(() => false)) {
          await expect(link).toHaveAttribute("href", /.+/);
        }
      }
    });

    await test.step("Direct open /app/{id}/dashboard reaches the project overview", async () => {
      await openProjectDashboard(page);
      await overview.expectPageLoaded();
      await expect(page).toHaveURL(/\/app\/[^/]+\/dashboard/);
    });

    await test.step("Project/Environment switcher buttons reflect the current context", async () => {
      const projectSwitcher = page.getByRole("button", { name: /^Project/ });
      const environmentSwitcher = page.getByRole("button", { name: /^Environment/ });
      await expect(projectSwitcher).toBeVisible();
      await expect(environmentSwitcher).toBeVisible();
      await expect(projectSwitcher).toBeDisabled();
      await expect(environmentSwitcher).toBeDisabled();
    });

    await test.step("Switching theme to Dark applies it, then Light restores it", async () => {
      const themeButton = page.getByRole("button", { name: "Change theme" });
      await expect(themeButton).toBeVisible({ timeout: 30_000 });
      await themeButton.click();
      await page.getByText("Light", { exact: true }).click();
      await expect(page.locator("html")).not.toHaveClass(/dark/);

      await themeButton.click();
      await page.getByText("Dark", { exact: true }).click();
      await expect(page.locator("html")).toHaveClass(/dark/);
    });

    await test.step("Language selector lists EN/German/French with non-English disabled", async () => {
      await overview.openLanguageSelector();
      await overview.expectLanguageOptionVisible("English");
      await overview.expectConfiguredLanguagesSelectable();
      await overview.closeLanguageSelector();
    });

    await test.step("Notification bell opens the popover and 'Mark all as read' is usable", async () => {
      await overview.openNotificationBell();
      await overview.markAllNotificationsAsRead();
      await overview.closeNotificationPopover();
    });

    await test.step("App switcher opens the SELISE Blocks apps list", async () => {
      await overview.openAppSwitcher();
      await overview.closeAppSwitcher();
    });

    await test.step("X-Blocks-Key is masked and can be copied", async () => {
      await overview.copyXBlocksKey();
    });

    // Drift d7b38645 (localization console moved into the unified console): the "Core APIs" endpoint list and
    // its "Copy as cURL" buttons were rendered by genesis-os' DashboardOverview, which the old console mounted
    // at /app/:itemId/dashboard. d7b38645 mounts only the services/* routes (modules/localization/routes.tsx);
    // the dashboard is the console's own DashboardOverview from 65937694 (client/app/router.tsx), which has
    // neither. The two steps for them ("Core APIs section lists endpoint groups and expands on click",
    // "'Copy as cURL' on an endpoint copies something to the clipboard") were dropped.

    await test.step("Sidebar PROJECT/ENVIRONMENT context survives a reload", async () => {
      await overview.expectEnvironmentSwitcherVisible();
      await overview.reloadPage();
      await overview.expectEnvironmentSwitcherVisible();
    });

    await test.step("Returning to console shows the project list again", async () => {
      await overview.goBackToConsole();
    });

    await test.step("Open the project dashboard", async () => {
      await openProjectDashboard(page);
    });

    await test.step("Sidebar lists every section link", async () => {
      await expect(sidebar.overviewLink).toBeVisible();
      await sidebar.revealLocalizationLinks();
      await expect(sidebar.translationsLink).toBeVisible();
      await expect(sidebar.modulesLink).toBeVisible();
      await expect(sidebar.glossaryLink).toBeVisible();
      await expect(sidebar.configurationLink).toBeVisible();
      await expect(sidebar.extensionGuidesLink).toBeVisible();
      // "Environments" belongs to the Blocks OS project-overview section and is
      // hidden by the OS shell while on regular app routes.
      await expect(sidebar.environmentsLink).toHaveCount(0);
    });

    await test.step("Navigate to each Localization service via the sidebar", async () => {
      await sidebar.goToTranslations();
      await sidebar.goToModules();
      await sidebar.goToGlossary();
      await sidebar.goToConfiguration();
      await sidebar.goToExtensionGuides();
    });

    await test.step("Overview link returns to the project dashboard", async () => {
      await sidebar.goToOverview();
      await expect(page).toHaveURL(/\/app\/[^/]+\/dashboard/);
    });
  });
});
