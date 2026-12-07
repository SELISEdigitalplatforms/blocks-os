import { test, expect } from "../../support/test-base";
import {
  EXTENSION_GUIDE_IMAGE_PATH,
  ExtensionGuidesPage,
  OLD_EXTENSION_GUIDE_IMAGE_URL,
  type ExpectedGuideImage,
} from "../../support/pages/extension-guides.page";
import { openExtensionGuides } from "../../support/localization-helpers";

const GUIDE_STEPS: { name: string; images: ExpectedGuideImage[] }[] = [
  {
    name: "Open Manage Instances",
    images: [
      {
        file: "guide_1.png",
        alt: "SELISE Blocks sign-in screen highlighting the Manage instances button",
        width: 708,
        height: 1394,
      },
    ],
  },
  {
    name: "Add a cloud instance",
    images: [
      {
        file: "guide_2.png",
        alt: "Manage Instances screen showing the Add Cloud Instance button",
        width: 708,
        height: 1396,
      },
    ],
  },
  {
    name: "Enter the instance details",
    images: [
      {
        file: "guide_3.png",
        alt: "Manual setup form with the instance name, version, API URL, and X-Blocks-Key fields",
        width: 696,
        height: 1350,
      },
      {
        file: "guide_4.png",
        alt: "JSON setup form for adding a Blocks OS V4 instance configuration",
        width: 698,
        height: 1380,
      },
    ],
  },
  {
    name: "Save and select the instance",
    images: [
      {
        file: "guide_5.png",
        alt: "Manage Instances screen showing saved Blocks Cloud and Blocks OS instances",
        width: 698,
        height: 1384,
      },
    ],
  },
  {
    name: "Sign in",
    images: [
      {
        file: "guide_6.png",
        alt: "SELISE Blocks sign-in screen with the instance selector open",
        width: 704,
        height: 1392,
      },
      {
        file: "guide_7.png",
        alt: "SELISE Blocks sign-in screen with a Blocks OS instance selected",
        width: 704,
        height: 1380,
      },
    ],
  },
];

test.describe("Extension Guides", () => {
  test.beforeEach(async ({ page }) => {
    await openExtensionGuides(page);
  });

  test("Extension Guides Page", async ({ page }) => {
    const guides = new ExtensionGuidesPage(page);

    await test.step("Extension Guides page loads with main sections", async () => {
      await guides.expectPageLoaded();
      await guides.expectConnectBlocksVisible();
    });

    const extensionRow = page.getByRole("button", {
      name: "Install the browser extension",
    });

    await test.step("Set up a Blocks instance: expand/collapse the browser-extension accordion", async () => {
      await guides.expectAccordionCollapsed(extensionRow);
      await guides.expandAccordion(extensionRow);
    });

    // The external store page is not loaded: from the runner Google shows a
    // cookie-consent page first (approved on #345, Q2: B).
    await test.step("Chrome Web Store link points to the extension's store listing", async () => {
      await guides.expectChromeWebStoreLinkTargetsListing();
      await guides.collapseAccordion(extensionRow);
      await guides.expectAccordionCollapsed(extensionRow);
    });

    await test.step("Remaining setup-step accordions expand and collapse", async () => {
      const accordions = [
        "Open Manage Instances",
        "Add a cloud instance",
        "Enter the instance details",
        "Save and select the instance",
        "Sign in",
      ];
      for (const name of accordions) {
        const row = guides.getAccordionButton(name);
        await guides.expectAccordionCollapsed(row);
        await guides.expandAccordion(row);
        await guides.collapseAccordion(row);
        await guides.expectAccordionCollapsed(row);
      }
    });

    await test.step("Alternative setup options section: copy buttons work", async () => {
      await guides.expectAlternativeSetupOptionsVisible();
      await guides.grantClipboardPermissions();
      await expect(page.getByRole("heading", { name: "JSON setup" })).toBeVisible();
      await guides.copyButton("Copy Blocks OS configuration");
      await expect(page.getByRole("heading", { name: "Manual setup" })).toBeVisible();
      await guides.copyButton("Copy API Base URL");
      await guides.copyButton("Copy X-Blocks-Key");
      await expect(
        page.getByRole("heading", { name: "Get the runtime configuration" }),
      ).toHaveCount(0);
      await expect(page.getByRole("button", { name: "Copy Terminal command" })).toHaveCount(0);
    });

    await test.step("Manage saved instances section is visible", async () => {
      await guides.expectActiveInstanceVisible();
      await guides.expectEditDetailsVisible();
      await guides.expectRemoveInstanceVisible();
    });
  });

  test("Setup-step screenshots load from the new path (SPEC22)", async ({ page }) => {
    const guides = new ExtensionGuidesPage(page);
    const responses: { url: string; status: number }[] = [];
    page.on("response", (response) => {
      if (response.url().includes("/extension-guide/")) {
        responses.push({ url: response.url(), status: response.status() });
      }
    });

    await test.step("No screenshot is requested while every step is collapsed (C2)", async () => {
      await guides.expectPageLoaded();
      expect(responses).toEqual([]);
    });

    await test.step("Each step shows its screenshots, loaded, with their real sizes (H1-H5, H8)", async () => {
      for (const { name, images } of GUIDE_STEPS) {
        const row = guides.getAccordionButton(name);
        await guides.expandAccordion(row);
        await guides.expectStepImagesLoaded(name, images);
        await guides.collapseAccordion(row);
      }
    });

    await test.step("Only the new path was requested, and every request succeeded (C1)", async () => {
      expect(responses.some((r) => OLD_EXTENSION_GUIDE_IMAGE_URL.test(r.url))).toBe(false);
      const fromNewPath = responses.filter((r) => r.url.includes(`${EXTENSION_GUIDE_IMAGE_PATH}/`));
      expect(fromNewPath.length).toBeGreaterThan(0);
      for (const r of fromNewPath) expect([200, 304]).toContain(r.status);
    });

    await test.step("The install step has no screenshot and keeps its store link (H10)", async () => {
      const row = guides.getAccordionButton("Install the browser extension");
      await guides.expandAccordion(row);
      await expect(guides.stepImages("Install the browser extension")).toHaveCount(0);
      await guides.expectChromeWebStoreLinkTargetsListing();
      await guides.collapseAccordion(row);
    });

    await test.step("The keyboard expands a step and the screenshots add no tab stop (H11, C8)", async () => {
      const row = guides.getAccordionButton("Sign in");
      await row.focus();
      await page.keyboard.press("Enter");
      await expect(row).toHaveAttribute("aria-expanded", "true");
      await guides.expectStepImagesLoaded("Sign in", GUIDE_STEPS[4].images);
      await page.keyboard.press("Tab");
      const focusedTag = await page.evaluate(() => document.activeElement?.tagName);
      expect(focusedTag).not.toBe("IMG");
    });
  });

  test("A screenshot that fails to load shows its alt text and the page keeps working (SPEC22 C3)", async ({
    page,
  }) => {
    const guides = new ExtensionGuidesPage(page);
    await page.route("**/localization/extension-guide/guide_5.png", (route) =>
      route.fulfill({ status: 404 }),
    );
    await page.reload();
    await guides.expectPageLoaded();

    const saveStep = guides.getAccordionButton("Save and select the instance");
    await guides.expandAccordion(saveStep);
    await guides.expectStepImageBroken(
      "Save and select the instance",
      GUIDE_STEPS[3].images[0].alt,
    );

    const signIn = guides.getAccordionButton("Sign in");
    await guides.expandAccordion(signIn);
    await guides.expectStepImagesLoaded("Sign in", GUIDE_STEPS[4].images);

    await guides.grantClipboardPermissions();
    await guides.copyButton("Copy Blocks OS configuration");
  });
});
