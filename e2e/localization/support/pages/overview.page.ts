import { type Page, type Locator, expect } from "@playwright/test";

export class OverviewPage {
  readonly page: Page;

  private readonly projectDetailsHeading: Locator;
  private readonly xBlocksKeyLabel: Locator;
  private readonly themeTablist: Locator;
  private readonly darkTab: Locator;
  private readonly lightTab: Locator;
  private readonly languageButton: Locator;
  private readonly notificationBell: Locator;
  private readonly appsSwitcherButton: Locator;
  private readonly backToConsoleButton: Locator;
  private configuredLanguageCodes: string[] | null = null;

  constructor(page: Page) {
    this.page = page;

    // Drift d7b38645 (localization console moved into the unified console): the dashboard is the Blocks OS
    // project overview, headed by the project name with an "X-Blocks-Key:" row; there is no "Project
    // Details" heading and no Core APIs section any more.
    this.projectDetailsHeading = page.getByRole("main").getByRole("heading", { level: 1 });
    this.xBlocksKeyLabel = page.getByText("X-Blocks-Key:", { exact: true });
    this.themeTablist = page.getByRole("tablist").first();
    this.darkTab = this.themeTablist.locator('[aria-controls$="-content-dark"]');
    this.lightTab = this.themeTablist.locator('[aria-controls$="-content-light"]');
    // Drift (201e8976, genesis-os 4.5.0): the switcher is a "Change language" button showing the
    // current code, and its menu lists the languages as radio items (still with `lang`).
    this.languageButton = page.getByRole("button", { name: "Change language" });
    this.notificationBell = page.getByTestId("notification-bell");
    this.appsSwitcherButton = page.getByRole("button", { name: "SELISE Blocks apps" });
    this.backToConsoleButton = page.getByRole("button", { name: "Back to console" });
  }

  async expectPageLoaded() {
    await expect(this.projectDetailsHeading).toBeVisible({ timeout: 15_000 });
    await expect(this.xBlocksKeyLabel).toBeVisible();
  }

  /**
   * Records the project's configured localization languages as the app loads them for its
   * language menu (genesis-os: GET /api/Language/Gets on every page load). Call it before the
   * first navigation.
   */
  trackConfiguredLanguages() {
    this.page.on("response", async (response) => {
      if (!new URL(response.url()).pathname.toLowerCase().endsWith("/api/language/gets")) return;
      try {
        const body: unknown = await response.json();
        if (!Array.isArray(body)) return;
        const codes = body
          .map((item: Record<string, unknown>) => item.languageCode ?? item.LanguageCode)
          .filter((code): code is string => typeof code === "string" && code.trim() !== "")
          .map((code) => code.trim().toLowerCase().split(/[-_]/)[0]);
        // English is always offered, configured or not (genesis-os).
        if (codes.length > 0) this.configuredLanguageCodes = [...new Set([...codes, "en"])].sort();
      } catch {
        // Not JSON (for example a redirect); the check waits for a usable response.
      }
    });
  }

  async openLanguageSelector() {
    await expect(this.languageButton).toHaveText(/^en$/i);
    await this.languageButton.click();
  }

  async expectLanguageOptionVisible(language: string) {
    await expect(this.page.getByRole("menuitemradio", { name: language })).toBeVisible();
  }

  /**
   * Drift (201e8976, genesis-os 4.5.0): the menu lists the project's configured languages as
   * radio items and disables none of them, where it used to show every non-English item disabled.
   */
  async expectConfiguredLanguagesSelectable() {
    await expect
      .poll(() => this.configuredLanguageCodes, {
        timeout: 15_000,
        message: "the app loaded the project's languages from /api/Language/Gets",
      })
      .not.toBeNull();
    const languageItems = this.page.locator('[role="menuitemradio"][lang]');
    await expect
      .poll(async () =>
        (
          await languageItems.evaluateAll((items) => items.map((item) => item.getAttribute("lang")))
        ).sort(),
      )
      .toEqual(this.configuredLanguageCodes);
    for (const item of await languageItems.all()) {
      await expect(item).toBeVisible();
      await expect(item).not.toHaveAttribute("aria-disabled", "true");
    }
  }

  async closeLanguageSelector() {
    await this.page.keyboard.press("Escape");
  }

  async openNotificationBell() {
    await this.notificationBell.click();
    await expect(this.page.getByText("Notifications", { exact: true })).toBeVisible({
      timeout: 15_000,
    });
  }

  async markAllNotificationsAsRead() {
    const markAllRead = this.page.getByRole("button", { name: "Mark all as read" });
    if (await markAllRead.isVisible().catch(() => false)) {
      await markAllRead.click({ force: true, timeout: 10_000 }).catch(() => {});
    }
  }

  async closeNotificationPopover() {
    await this.page.keyboard.press("Escape");
  }

  async openAppSwitcher() {
    await this.appsSwitcherButton.click();
    await expect(this.page.getByText("SELISE Blocks", { exact: true })).toBeVisible();
  }

  async closeAppSwitcher() {
    await this.page.keyboard.press("Escape");
  }

  async copyXBlocksKey() {
    await this.page.context().grantPermissions(["clipboard-read", "clipboard-write"]);
    // Drift d7b38645: the row is "X-Blocks-Key:" with a "Copy" button (unified console project overview).
    const keyRow = this.xBlocksKeyLabel.locator("..");
    await expect(keyRow).toContainText("*");
    await this.page.evaluate(() => navigator.clipboard.writeText(""));
    await keyRow.getByRole("button", { name: "Copy" }).click();
    await expect
      .poll(async () => (await this.page.evaluate(() => navigator.clipboard.readText())).trim(), {
        timeout: 10_000,
      })
      .toMatch(/^\w{20,}$/);
  }

  async reloadPage() {
    await this.page.reload();
    await expect(this.projectDetailsHeading).toBeVisible({ timeout: 30_000 });
  }

  async expectEnvironmentSwitcherVisible() {
    await expect(this.page.getByRole("button", { name: /Environment/i })).toBeVisible();
  }

  async goBackToConsole() {
    if (await this.backToConsoleButton.isVisible().catch(() => false)) {
      await this.backToConsoleButton.click();
      await expect(this.page.getByRole("heading", { name: "Your Blocks Projects" })).toBeVisible({
        timeout: 30_000,
      });
    }
  }
}
