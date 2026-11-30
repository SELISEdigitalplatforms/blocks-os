import { type Page, type Locator, expect } from "@playwright/test";

/**
 * Drift d7b38645 (localization console moved into the unified console, suite moved in PR #30 3ca016a8):
 * the old console had top-level Localization links; the unified console's side nav nests them in a
 * collapsible "Localization" group (client/app/modules/localization/nav.ts), and its project dashboard is
 * the Blocks OS one (project name heading and "X-Blocks-Key:", no "Project Details").
 */
export class Sidebar {
  readonly page: Page;

  readonly navigation: Locator;
  readonly localizationGroup: Locator;
  readonly overviewLink: Locator;
  readonly translationsLink: Locator;
  readonly modulesLink: Locator;
  readonly glossaryLink: Locator;
  readonly configurationLink: Locator;
  readonly extensionGuidesLink: Locator;
  readonly environmentsLink: Locator;

  constructor(page: Page) {
    this.page = page;

    this.navigation = page.getByRole("navigation").first();
    this.localizationGroup = this.navigation.getByRole("button", {
      name: "Localization",
      exact: true,
    });
    const link = (name: string) => this.navigation.getByRole("link", { name, exact: true });
    this.overviewLink = link("Overview");
    this.translationsLink = link("Translations");
    this.modulesLink = link("Modules");
    this.glossaryLink = link("Glossary");
    this.configurationLink = link("Configuration");
    this.extensionGuidesLink = link("Extension Guides");
    this.environmentsLink = page.getByRole("link", { name: "Environments" });
  }

  /** Expands the "Localization" group when its links are not showing yet (never collapses it). */
  async revealLocalizationLinks() {
    await expect(this.localizationGroup).toBeVisible({ timeout: 30_000 });
    await expect(async () => {
      if (!(await this.translationsLink.isVisible())) {
        await this.localizationGroup.click({ timeout: 5_000 });
      }
      await expect(this.translationsLink).toBeVisible({ timeout: 2_000 });
    }).toPass({ timeout: 15_000 });
  }

  /** The dashboard's ready marker: the "X-Blocks-Key:" label of the project overview. */
  dashboardReady() {
    return this.page.getByText("X-Blocks-Key:", { exact: true });
  }

  async goToOverview() {
    await this.overviewLink.click();
    await expect(this.dashboardReady()).toBeVisible({ timeout: 15_000 });
  }

  async goToTranslations() {
    await this.revealLocalizationLinks();
    await this.translationsLink.click();
    await expect(this.page.getByRole("heading", { name: "Configure keys" })).toBeVisible({
      timeout: 15_000,
    });
  }

  async goToModules() {
    await this.revealLocalizationLinks();
    await this.modulesLink.click();
    await expect(this.page.getByRole("heading", { name: "Language Modules" })).toBeVisible({
      timeout: 15_000,
    });
  }

  async goToGlossary() {
    await this.revealLocalizationLinks();
    await this.glossaryLink.click();
    await expect(this.page.getByRole("heading", { name: "Glossary", exact: true })).toBeVisible({
      timeout: 15_000,
    });
  }

  async goToConfiguration() {
    await this.revealLocalizationLinks();
    await this.configurationLink.click();
    await expect(this.page.getByRole("heading", { name: "Configure Languages" })).toBeVisible({
      timeout: 15_000,
    });
  }

  async goToExtensionGuides() {
    await this.revealLocalizationLinks();
    await this.extensionGuidesLink.click();
    await expect(this.page.getByRole("heading", { name: "Extension Guides" })).toBeVisible({
      timeout: 15_000,
    });
  }
}
