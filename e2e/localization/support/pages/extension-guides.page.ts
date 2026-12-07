import { type Page, type Locator, expect } from "@playwright/test";

const CHROME_WEB_STORE_LISTING_URL =
  "https://chromewebstore.google.com/detail/selise-blocks-assistant/ehnhmdghlkaeaiinoahgipdeogkikjem";

/** Where the setup-step screenshots are served from (SPEC22 A1). */
export const EXTENSION_GUIDE_IMAGE_PATH = "/assets/images/localization/extension-guide";
/**
 * Matches the pre-SPEC22 folder (directly under images/), whose 404s browsers may have cached as
 * immutable. Nothing may request it; the new folder (under localization/) does not match.
 */
export const OLD_EXTENSION_GUIDE_IMAGE_URL = /\/images\/extension-guide\//;

export interface ExpectedGuideImage {
  file: string;
  alt: string;
  width: number;
  height: number;
}

export class ExtensionGuidesPage {
  readonly page: Page;

  private readonly heading: Locator;
  private readonly setupHeading: Locator;
  private readonly jsonSetupHeading: Locator;
  private readonly manageSavedInstancesHeading: Locator;
  private readonly connectBlocksText: Locator;

  constructor(page: Page) {
    this.page = page;

    this.heading = page.getByRole("heading", { name: "Extension Guides" });
    this.setupHeading = page.getByRole("heading", { name: "Set up a Blocks instance" });
    this.jsonSetupHeading = page.getByRole("heading", { name: "JSON setup" });
    this.manageSavedInstancesHeading = page.getByRole("heading", {
      name: "Manage saved instances",
    });
    this.connectBlocksText = page.getByText(/Connect SELISE Blocks/);
  }

  async expectPageLoaded() {
    await expect(this.heading).toBeVisible({ timeout: 15_000 });
    await expect(this.setupHeading).toBeVisible();
    await expect(this.jsonSetupHeading).toBeVisible();
    await expect(this.manageSavedInstancesHeading).toBeVisible();
  }

  async expectConnectBlocksVisible() {
    await expect(this.connectBlocksText).toBeVisible();
  }

  getAccordionButton(name: string): Locator {
    return this.page.getByRole("button", { name });
  }

  /** The screenshots inside a setup step's accordion item. */
  stepImages(name: string): Locator {
    // The Radix item is the trigger's nearest <div data-state> (the trigger sits in an <h3>).
    return this.getAccordionButton(name)
      .locator("xpath=ancestor::div[@data-state][1]")
      .locator("img");
  }

  /** Asserts an expanded step shows exactly these screenshots, loaded, in this order (SPEC22 H1-H5, H8). */
  async expectStepImagesLoaded(name: string, expected: ExpectedGuideImage[]) {
    const images = this.stepImages(name);
    await expect(images).toHaveCount(expected.length);
    for (const [index, image] of expected.entries()) {
      const img = images.nth(index);
      await expect(img).toBeVisible();
      await expect(img).toHaveAttribute("src", `${EXTENSION_GUIDE_IMAGE_PATH}/${image.file}`);
      await expect(img).toHaveAttribute("alt", image.alt);
      await expect(img).toHaveAttribute("width", String(image.width));
      await expect(img).toHaveAttribute("height", String(image.height));
      await expect
        .poll(() => img.evaluate((el: HTMLImageElement) => (el.complete ? el.naturalWidth : -1)))
        .toBe(image.width);
    }
  }

  /** Asserts a screenshot failed to load and keeps its alt text (SPEC22 C3). */
  async expectStepImageBroken(name: string, alt: string) {
    const img = this.stepImages(name).first();
    await expect(img).toHaveAttribute("alt", alt);
    await expect
      .poll(() => img.evaluate((el: HTMLImageElement) => (el.complete ? el.naturalWidth : -1)))
      .toBe(0);
  }

  async expectAccordionCollapsed(button: Locator) {
    await expect(button).toBeVisible();
    await expect(button).toHaveAttribute("aria-expanded", "false");
    await expect(button).toHaveAttribute("data-state", "closed");
  }

  async expandAccordion(button: Locator) {
    await button.click();
    await expect(button).toHaveAttribute("aria-expanded", "true");
    await expect(button).toHaveAttribute("data-state", "open");
  }

  async collapseAccordion(button: Locator) {
    await button.click();
    await expect(button).toHaveAttribute("aria-expanded", "false");
    await expect(button).toHaveAttribute("data-state", "closed");
  }

  /**
   * Asserts the Chrome Web Store link points to the extension's store listing
   * without opening it. From the E2E runner Google serves a cookie-consent page
   * before the listing, so loading the external page is not reliable
   * (approved on blocks-localization#345, Q2: B).
   */
  async expectChromeWebStoreLinkTargetsListing() {
    const link = this.page.getByRole("link", { name: "Chrome Web Store" });
    await expect(link).toBeVisible();
    await expect(link).toHaveAttribute("href", CHROME_WEB_STORE_LISTING_URL);
    await expect(link).toHaveAttribute("target", "_blank");
    await expect(link).toHaveAttribute("rel", "noopener noreferrer");
  }

  async bringMainPageToFront() {
    await this.page.bringToFront();
  }

  async grantClipboardPermissions() {
    await this.page.context().grantPermissions(["clipboard-read", "clipboard-write"]);
  }

  async copyButton(name: string) {
    const button = this.page.getByRole("button", { name });
    await button.click();
    await expect
      .poll(
        async () => {
          if (
            await this.page
              .getByText("Copied")
              .isVisible()
              .catch(() => false)
          )
            return "toast";
          const label = await button.getAttribute("aria-label");
          if (label && /copied/i.test(label)) return "label";
          try {
            const text = await this.page.evaluate(async () => navigator.clipboard.readText());
            if (text.length > 0) return "clipboard";
          } catch {
            // Clipboard may be blocked in some headed runs.
          }
          return null;
        },
        { timeout: 5000 },
      )
      .not.toBeNull();
  }

  async expectAlternativeSetupOptionsVisible() {
    await expect(
      this.page.getByRole("heading", { name: "Alternative setup options" }),
    ).toBeVisible();
  }

  async expectActiveInstanceVisible() {
    await expect(this.page.getByRole("heading", { name: "Active instance" })).toBeVisible();
  }

  async expectEditDetailsVisible() {
    await expect(this.page.getByRole("heading", { name: "Edit details" })).toBeVisible();
  }

  async expectRemoveInstanceVisible() {
    await expect(this.page.getByRole("heading", { name: "Remove an instance" })).toBeVisible();
  }
}
