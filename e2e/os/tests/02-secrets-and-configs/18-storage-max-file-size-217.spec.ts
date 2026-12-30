import type { Page, TestInfo } from "@playwright/test";
import { test, expect } from "../../../support/test-base";
import { setConsoleThemeFlow } from "../../pages/secrets-and-configs/oidc";
import {
  MAX_FILE_SIZE_CEILING_MESSAGE,
  MAX_FILE_SIZE_LABEL,
  STORAGE_SAVE_URL,
  clearStorageFiltersFlow,
  fillAwsFixtureFlow,
  navigateToStorageFlow,
  openAddStorageDialogFlow,
  openEditStorageConfigurationFlow,
  openStorageDetailsDrawerByNameFlow,
  recordStorageSaveRequests,
  selectProviderFlow,
  selectStorageProviderFilterFlow,
  setMaxFileSizeFlow,
  storageCardByName,
  storageDetailBreadcrumb,
  storageDialogSaveButton,
  trackStorageConfigurationsForCleanup,
} from "../../pages/secrets-and-configs/storage";

// #217 / spec blocks-os-net-react#221 §10: the Maximum File Size ceiling of a storage configuration
// is 100 MB (104,857,600 bytes). Form boundary only (D6): no file upload and no direct API call; the
// API boundary is unit-tested. Criteria: H1, H2, H5, C1, C2.
// #397 (story #243) spec §10 (steps 8-14): the same AWS configuration shows its name as
// the card heading with "AWS" under it, in the provider filter, search, details drawer and detail
// page. Criteria: H1, H2, H3, H5, H7, H8. Create directory (H11, H12) is unit-tested only.

const VIEWPORTS = [
  { width: 1440, height: 900 },
  { width: 768, height: 1024 },
];

async function shot(page: Page, info: TestInfo, name: string) {
  const file = info.outputPath(`${name}.png`);
  await page.screenshot({ path: file, fullPage: true });
  await info.attach(name, { path: file, contentType: "image/png" });
}

const ADD_HEADING = "Add Storage Configuration";
const EDIT_HEADING = "Edit Storage Configuration";
const HUNDRED_MB_IN_BYTES = 104_857_600;
const CHECK_FIELDS_TOAST = "Please check the highlighted fields and try again.";

type SaveBody = { maxFileSizeInBytes?: number; updateRequest?: boolean; itemId?: string | null };
type SaveResponse = {
  isSuccess?: boolean;
  itemId?: string;
  ItemId?: string;
  errors?: Record<string, string>;
};

test.describe("flows", () => {
  // Teardown: delete the configuration this run saved, so it no longer piles up in the shared project.
  let storageCleanup: ReturnType<typeof trackStorageConfigurationsForCleanup> | undefined;
  test.afterEach(async () => {
    await storageCleanup?.remove();
    storageCleanup = undefined;
  });

  test("#217 Storage Maximum File Size: 101 and 100.000001 MB are refused in the form, 100 MB saves on add and edit", async ({
    page,
  }, testInfo) => {
    // 180 s for the #217 steps, plus the #397 steps: four theme and viewport rounds of screenshots.
    test.setTimeout(420_000);
    const saveRequests = recordStorageSaveRequests(page);
    const name = `E2E Max Size ${Date.now()}`;
    storageCleanup = trackStorageConfigurationsForCleanup(page);
    storageCleanup.add(name);
    const maxFileSize = page.getByRole("dialog").getByLabel(MAX_FILE_SIZE_LABEL);
    let createdItemId: string | undefined;

    // C1/C2: the refusal happens in the form. The request check covers a 3 s window after the
    // click, so a Save request sent late still fails the step.
    const expectRefusedInForm = async (criterion: string, heading: string, value: string) => {
      const before = saveRequests.length;
      await setMaxFileSizeFlow(page, value);
      await expect(maxFileSize, `${criterion}: the field holds ${value}`).toHaveValue(value);
      const sent = page
        .waitForRequest(
          (request) => request.method() === "POST" && STORAGE_SAVE_URL.test(request.url()),
          { timeout: 3000 },
        )
        .then(
          () => true,
          () => false,
        );
      await storageDialogSaveButton(page, heading).click();
      await expect(page.getByText(MAX_FILE_SIZE_CEILING_MESSAGE)).toBeVisible();
      await expect(page.getByText(CHECK_FIELDS_TOAST).first()).toBeVisible();
      await expect(page.getByRole("heading", { name: heading })).toBeVisible();
      expect(await sent, `${criterion}: no Save request for ${value} MB`).toBe(false);
      expect(saveRequests.length - before, `${criterion}: no Save request for ${value} MB`).toBe(0);
    };

    await test.step("1. Navigate to Secrets & Configs > Storage", async () => {
      await navigateToStorageFlow(page);
    });

    await test.step("2. C1 (add): 101 MB shows 'Must be at most 100 MB', the dialog stays open, no request", async () => {
      await openAddStorageDialogFlow(page);
      await selectProviderFlow(page, "AWS");
      await fillAwsFixtureFlow(page, name);
      await expectRefusedInForm("C1", ADD_HEADING, "101");
    });

    await test.step("3. C2: 100.000001 MB (104,857,601 bytes) is refused the same way", async () => {
      await expectRefusedInForm("C2", ADD_HEADING, "100.000001");
    });

    await test.step("4. H1: 100 MB sends one create request of 104857600 bytes and saves", async () => {
      const before = saveRequests.length;
      await setMaxFileSizeFlow(page, "100");
      const responsePromise = page.waitForResponse(
        (response) =>
          response.request().method() === "POST" && STORAGE_SAVE_URL.test(response.url()),
      );
      await storageDialogSaveButton(page, ADD_HEADING).click();
      const response = await responsePromise;

      expect(saveRequests.length - before, "H1: exactly one Save request").toBe(1);
      const body = saveRequests[before].postDataJSON() as SaveBody;
      expect(body.maxFileSizeInBytes, "H1: maxFileSizeInBytes").toBe(HUNDRED_MB_IN_BYTES);
      expect(body.updateRequest, "H1: a create request").toBe(false);

      const result = (await response.json().catch(() => ({}))) as SaveResponse;
      expect(
        result.isSuccess,
        `Save refused with errors ${JSON.stringify(result.errors ?? {})}; an error key other than MaxFileSizeInBytes is an environment or fixture problem, not #217`,
      ).toBe(true);
      createdItemId = result.itemId ?? result.ItemId;
      expect(createdItemId, "H1: the create response names the new configuration").toBeTruthy();

      await expect(page.getByRole("heading", { name: ADD_HEADING })).toBeHidden({
        timeout: 15000,
      });
      await expect(page.getByText("New configuration added successfully").first()).toBeVisible();
    });

    await test.step("5. H5: Edit on the card prefills Maximum File Size with 100", async () => {
      await openEditStorageConfigurationFlow(page, name);
      await expect(maxFileSize, "H5: prefilled with 100").toHaveValue("100");
    });

    await test.step("6. C1 (edit): 101 MB is refused in the edit form, no request", async () => {
      await expectRefusedInForm("C1", EDIT_HEADING, "101");
    });

    await test.step("7. H2: 100 MB sends one update request for this configuration and saves", async () => {
      const before = saveRequests.length;
      await setMaxFileSizeFlow(page, "100");
      const responsePromise = page.waitForResponse(
        (response) =>
          response.request().method() === "POST" && STORAGE_SAVE_URL.test(response.url()),
      );
      await storageDialogSaveButton(page, EDIT_HEADING).click();
      const response = await responsePromise;

      expect(saveRequests.length - before, "H2: exactly one Save request").toBe(1);
      const body = saveRequests[before].postDataJSON() as SaveBody;
      expect(body.updateRequest, "H2: an update request").toBe(true);
      expect(body.maxFileSizeInBytes, "H2: maxFileSizeInBytes").toBe(HUNDRED_MB_IN_BYTES);
      expect(body.itemId, "H2: the update targets the configuration created in step 4").toBe(
        createdItemId,
      );
      const result = (await response.json().catch(() => ({}))) as SaveResponse;
      expect(
        result.isSuccess,
        `H2: update refused with ${JSON.stringify(result.errors ?? {})}`,
      ).toBe(true);
      await expect(page.getByText("Configuration updated successfully").first()).toBeVisible();
    });

    const card = storageCardByName(page, name);
    const cardHeading = card.getByRole("heading", { level: 3, name, exact: true });

    await test.step("8. #397 H1/H2/H3: the card's heading is the name, with AWS (not SFTP) under it", async () => {
      await expect(page.getByRole("heading", { name: EDIT_HEADING })).toBeHidden({
        timeout: 15000,
      });
      await clearStorageFiltersFlow(page);
      await expect(card).toHaveCount(1, { timeout: 15000 });
      await expect(cardHeading).toBeVisible();
      await expect(card.getByText("AWS", { exact: true }), "H3: provider label").toBeVisible();
      await expect(card.getByText("SFTP", { exact: true }), "H3: never SFTP").toHaveCount(0);
    });

    await test.step("9. #397 H1: the card heading holds the full name in title", async () => {
      await expect(cardHeading).toHaveAttribute("title", name);
    });

    await test.step("10. #397 H5: Provider filter AWS keeps the card", async () => {
      await selectStorageProviderFilterFlow(page, "AWS");
      await expect(card).toBeVisible({ timeout: 10000 });
      await clearStorageFiltersFlow(page);
    });

    await test.step("11. #397 H7: search AWS finds the card; search by name finds exactly one card", async () => {
      const search = page.getByPlaceholder("Search...").first();
      await search.fill("AWS");
      await expect(card).toBeVisible({ timeout: 10000 });
      await search.fill(name);
      await expect(card).toHaveCount(1, { timeout: 10000 });
      await expect(page.getByRole("heading", { level: 3, name, exact: true })).toHaveCount(1);
      await expect(card).toBeVisible();
      await clearStorageFiltersFlow(page);
    });

    await test.step("12. #397 H3: View Details shows the name and the provider AWS", async () => {
      const drawer = await openStorageDetailsDrawerByNameFlow(page, name);
      await expect(drawer.getByText(name, { exact: true })).toBeVisible();
      await expect(drawer.getByText("AWS", { exact: true })).toBeVisible();
      await page.keyboard.press("Escape");
      await expect(drawer).toBeHidden();
    });

    await test.step("13. #397 H8: the detail page title and breadcrumb show the name", async () => {
      await cardHeading.click();
      await expect(page.getByRole("heading", { level: 1, name, exact: true })).toBeVisible({
        timeout: 15000,
      });
      const breadcrumb = storageDetailBreadcrumb(page, name);
      await expect(breadcrumb.getByText("Storage", { exact: true })).toBeVisible();
      await expect(breadcrumb.getByText(name, { exact: true })).toBeVisible();
      await breadcrumb.getByText("Storage", { exact: true }).click();
      await expect(card).toBeVisible({ timeout: 15000 });
    });

    await test.step("14. #397 §4.4: screenshots of the list, drawer and detail header", async () => {
      try {
        for (const theme of ["light", "dark"] as const) {
          await setConsoleThemeFlow(page, theme);
          for (const viewport of VIEWPORTS) {
            const tag = `${theme}-${viewport.width}x${viewport.height}`;
            await page.setViewportSize(viewport);
            await page.getByPlaceholder("Search...").first().fill(name);
            await expect(card).toBeVisible({ timeout: 10000 });
            await shot(page, testInfo, `397-list-${tag}`);
            const drawer = await openStorageDetailsDrawerByNameFlow(page, name);
            await shot(page, testInfo, `397-drawer-${tag}`);
            await page.keyboard.press("Escape");
            await expect(drawer).toBeHidden();
            await cardHeading.click();
            await expect(page.getByRole("heading", { level: 1, name, exact: true })).toBeVisible({
              timeout: 15000,
            });
            await shot(page, testInfo, `397-detail-${tag}`);
            await storageDetailBreadcrumb(page, name).getByText("Storage", { exact: true }).click();
            await expect(page.getByPlaceholder("Search...").first()).toBeVisible({
              timeout: 15000,
            });
          }
        }
      } finally {
        await page.setViewportSize(VIEWPORTS[0]);
        await setConsoleThemeFlow(page, "system").catch(() => {});
      }
    });
  });
});
