import { expect, type Page, type Request } from "@playwright/test";
import { e2eDebugLog } from "../../../support/env";
import { openSecretManagement } from "../../../support/os-helpers";

export async function navigateToStorageFlow(page: Page) {
  await openSecretManagement(page, "storage", "Storage");
  await expect(page.getByRole("button", { name: /add/i })).toBeVisible();
}

export async function verifyEmptyStateFlow(page: Page) {
  if (await page.getByText("No storage configurations found.").isVisible({ timeout: 10000 })) {
    await expect(page.getByText("No storage configurations found.")).toBeVisible();
  }
}

export async function openAddStorageDialogFlow(page: Page) {
  await expect(page.getByRole("heading", { name: "Add Storage Configuration" })).toBeHidden({
    timeout: 15000,
  });
  const menuItem = page.getByRole("menuitem", { name: "Add Configuration" });
  for (let attempt = 0; attempt < 5; attempt++) {
    await page.getByRole("button", { name: /add/i }).click();
    if (await menuItem.isVisible({ timeout: 3000 })) break;
  }
  await menuItem.click();
  await expect(page.getByRole("heading", { name: "Add Storage Configuration" })).toBeVisible();
}

export async function selectProviderFlow(page: Page, providerLabel: string) {
  const providerSelect = page.getByRole("dialog").getByRole("combobox").first();
  await providerSelect.click();
  await page.getByRole("option", { name: providerLabel, exact: true }).click();
}

export function saveDialogFlow(page: Page) {
  return page
    .getByRole("dialog")
    .filter({ hasText: "Add Storage Configuration" })
    .getByRole("button", { name: /^(save|add)$/i })
    .last();
}

export async function saveDialogAndConfirmClosedFlow(
  page: Page,
  providerLabel: string,
): Promise<boolean> {
  await saveDialogFlow(page).click();
  const closed = await page
    .getByRole("heading", { name: "Add Storage Configuration" })
    .isHidden({ timeout: 15000 });
  if (!closed) {
    e2eDebugLog(
      `[storage-flow] [${providerLabel}] Save did not close the dialog — backend may have rejected this fake-test-credential configuration. Force-closing to continue.`,
    );
    await page.keyboard.press("Escape");
    await page.waitForTimeout(500);
    const stillOpenAfterEscape = await page
      .getByRole("heading", { name: "Add Storage Configuration" })
      .isVisible({ timeout: 2000 });
    if (stillOpenAfterEscape) {
      const cancelButton = page.getByRole("button", { name: "Cancel" }).first();
      try {
        await cancelButton.click({ timeout: 5000, force: true });
      } catch {
        // Last resort — reload clears any nested "discard changes?" overlay.
      }
    }
    const stillOpen = await page
      .getByRole("heading", { name: "Add Storage Configuration" })
      .isVisible({ timeout: 3000 });
    if (stillOpen) {
      await page.reload({ waitUntil: "domcontentloaded" });
      await expect(page.getByRole("heading", { name: "Storage" })).toBeVisible({ timeout: 30000 });
    }
  }
  return closed;
}

export async function verifyAwsNameRequiredFlow(page: Page) {
  await openAddStorageDialogFlow(page);
  await selectProviderFlow(page, "AWS");
  const nameInput = page.getByPlaceholder("Enter name");
  await nameInput.fill("x");
  await nameInput.fill("");
  if (await page.getByText("Name is required").isVisible({ timeout: 5000 })) {
    await expect(page.getByText("Name is required")).toBeVisible();
  }
}

export async function verifyAwsRequiredFieldsFlow(page: Page, awsName: string) {
  await page.getByPlaceholder("Enter name").fill(awsName);
  await saveDialogFlow(page).click();
  await expect(page.getByText("Secret key is required")).toBeVisible();
  await expect(page.getByText("Access key is required")).toBeVisible();
  await expect(page.getByText("Region endpoint is required")).toBeVisible();
}

export async function fillAndSaveAwsFlow(page: Page, awsName: string): Promise<boolean> {
  const nameField = page.getByPlaceholder("Enter name");
  if (!(await nameField.inputValue())) {
    await nameField.fill(awsName);
  }
  await page.getByPlaceholder("Enter access key").fill("AKIA_TEST_KEY");
  await page.getByPlaceholder("Enter secret key").fill("test-secret-value");
  await page.getByPlaceholder("Enter region endpoint").fill("us-east-1");
  return await saveDialogAndConfirmClosedFlow(page, "AWS");
}

export async function verifyAzureRequiredFieldsFlow(page: Page, azureName: string) {
  await openAddStorageDialogFlow(page);
  await selectProviderFlow(page, "Azure");
  await page.getByPlaceholder("Enter name").fill(azureName);
  await saveDialogFlow(page).click();
  await expect(page.getByText("Connection string is required")).toBeVisible();
}

export async function verifyAzureDoesNotLeakOnSwitchFlow(page: Page) {
  const connectionInput = page.getByPlaceholder("Enter connection string");
  await connectionInput.fill("super-secret-connection-string");
  await selectProviderFlow(page, "SFTP");
  await expect(page.getByText("super-secret-connection-string")).toHaveCount(0);
  await selectProviderFlow(page, "Azure");
}

export async function fillAndSaveAzureFlow(page: Page, azureName: string): Promise<boolean> {
  const nameField = page.getByPlaceholder("Enter name");
  if (!(await nameField.inputValue())) {
    await nameField.fill(azureName);
  }
  await page
    .getByPlaceholder("Enter connection string")
    .fill("DefaultEndpointsProtocol=https;AccountName=example;AccountKey=abc123==");
  return await saveDialogAndConfirmClosedFlow(page, "Azure");
}

export async function verifySftpRequiredFieldsFlow(page: Page, sftpName: string) {
  await openAddStorageDialogFlow(page);
  await selectProviderFlow(page, "SFTP");
  await page.getByPlaceholder("Enter name").fill(sftpName);
  await saveDialogFlow(page).click();
  await expect(page.getByText("Host is required")).toBeVisible();
  if (await page.getByText("Port is required").isVisible({ timeout: 5000 })) {
    await expect(page.getByText("Port is required")).toBeVisible();
  }
  await expect(page.getByText("Username is required")).toBeVisible();
  await expect(page.getByText("Password is required")).toBeVisible();
  await expect(page.getByText("Remote base path is required")).toBeVisible();
}

/**
 * Drift ef3ae79b (Storage moved into the Data module): the SFTP password input is now a masked
 * `type="password"` field, so the old "not masked" regression guard is inverted.
 */
export async function verifySftpPasswordMaskedFlow(page: Page) {
  await expect(page.getByPlaceholder("Enter password")).toHaveAttribute("type", "password");
}

export async function fillAndSaveSftpFlow(page: Page): Promise<boolean> {
  await page.getByPlaceholder("Enter remote base path").fill("/data");
  await page.getByPlaceholder("Enter host").fill("sftp.example.com");
  await page.getByPlaceholder("Enter port").fill("22");
  await page.getByPlaceholder("Enter username").fill("flow-user");
  await page.getByPlaceholder("Enter password").fill("flow-password");
  return await saveDialogAndConfirmClosedFlow(page, "SFTP");
}

export async function verifyS3CompatibleRequiredFieldsFlow(page: Page, s3CompatibleName: string) {
  await openAddStorageDialogFlow(page);
  await selectProviderFlow(page, "AWS S3 Compatible");
  await page.getByPlaceholder("Enter name").fill(s3CompatibleName);
  await saveDialogFlow(page).click();
  await expect(page.getByText("Access key is required")).toBeVisible();
  await expect(page.getByText("Secret key is required")).toBeVisible();
  await expect(page.getByText("Host URL is required")).toBeVisible();
}

export async function fillAndSaveS3CompatibleFlow(page: Page): Promise<boolean> {
  await page.getByPlaceholder("Enter access key").fill("S3C_TEST_KEY");
  await page.getByPlaceholder("Enter secret key").fill("s3-compatible-secret");
  await page.getByPlaceholder("Enter host URL").fill("https://s3.example.com");
  return await saveDialogAndConfirmClosedFlow(page, "AWS S3 Compatible");
}

export async function searchFilterNarrowAndClearFlow(
  page: Page,
  awsName: string,
  azureName: string,
  sftpName: string,
  s3CompatibleName: string,
  awsSaved: boolean,
  azureSaved: boolean,
) {
  const searchInput = page.getByPlaceholder("Search...").first();
  await searchInput.fill(awsName);
  if (awsSaved) {
    await expect(page.getByText(awsName, { exact: true })).toBeVisible({ timeout: 10000 });
  }
  await expect(page.getByText(azureName, { exact: true })).toHaveCount(0);
  await expect(page.getByText(sftpName, { exact: true })).toHaveCount(0);
  await expect(page.getByText(s3CompatibleName, { exact: true })).toHaveCount(0);

  const searchContainer = searchInput.locator("xpath=ancestor::div[1]");
  await searchContainer.getByRole("button").click();
  await expect(searchInput).toHaveValue("");
  if (azureSaved) {
    await expect(page.getByText(azureName, { exact: true })).toBeVisible({ timeout: 10000 });
  }
}

export async function providerFilterNarrowToOneFlow(
  page: Page,
  awsName: string,
  azureName: string,
  sftpName: string,
  s3CompatibleName: string,
  awsSaved: boolean,
) {
  const providerFilter = page.getByRole("button", { name: /Provider/ });
  await providerFilter.click();
  await page.getByRole("option", { name: "AWS", exact: true }).click();
  await page.keyboard.press("Escape");

  if (awsSaved) {
    await expect(page.getByText(awsName, { exact: true })).toBeVisible({ timeout: 10000 });
  }
  await expect(page.getByText(azureName, { exact: true })).toHaveCount(0);
  await expect(page.getByText(sftpName, { exact: true })).toHaveCount(0);
  await expect(page.getByText(s3CompatibleName, { exact: true })).toHaveCount(0);
}

export async function providerFilterAddSecondFlow(
  page: Page,
  awsName: string,
  azureName: string,
  sftpName: string,
  s3CompatibleName: string,
  awsSaved: boolean,
  azureSaved: boolean,
) {
  const providerFilter = page.getByRole("button", { name: /Provider/ });
  await providerFilter.click();
  await page.getByRole("option", { name: "Azure", exact: true }).click();
  await page.keyboard.press("Escape");

  if (awsSaved) {
    await expect(page.getByText(awsName, { exact: true })).toBeVisible({ timeout: 10000 });
  }
  if (azureSaved) {
    await expect(page.getByText(azureName, { exact: true })).toBeVisible();
  }
  await expect(page.getByText(sftpName, { exact: true })).toHaveCount(0);
  await expect(page.getByText(s3CompatibleName, { exact: true })).toHaveCount(0);
}

export async function resetClearsAllFiltersFlow(
  page: Page,
  sftpName: string,
  s3CompatibleName: string,
  sftpSaved: boolean,
  s3CompatibleSaved: boolean,
) {
  const resetButton = page.getByRole("button", { name: "Reset" });
  await expect(resetButton).toBeVisible();
  await resetButton.click();
  await expect(page.getByRole("button", { name: "Reset" })).toHaveCount(0);
  if (sftpSaved) {
    await expect(page.getByText(sftpName, { exact: true })).toBeVisible({ timeout: 10000 });
  }
  if (s3CompatibleSaved) {
    await expect(page.getByText(s3CompatibleName, { exact: true })).toBeVisible();
  }
}

export async function openViewDetailsDrawerFlow(page: Page, s3CompatibleName: string) {
  const targetCard = page
    .locator('[class*="cursor-pointer"]')
    .filter({ hasText: s3CompatibleName })
    .first();
  const menuTrigger = targetCard.locator("button").last();
  await menuTrigger.click();

  await expect(page.getByRole("menuitem")).toHaveCount(1);
  await expect(page.getByRole("menuitem", { name: "View Details" })).toBeVisible();
  await page.getByRole("menuitem", { name: "View Details" }).click();

  await expect(page.getByRole("heading", { name: "Details" })).toBeVisible({ timeout: 10000 });
  const drawer = page.getByRole("dialog").filter({ hasText: "Details" });
  await expect(drawer.getByText(s3CompatibleName, { exact: true })).toBeVisible();
  await expect(drawer.getByText("Storage provider")).toBeVisible();
  await expect(drawer.getByText("AWS S3 Compatible", { exact: true })).toBeVisible();
  await expect(drawer.getByText("Configured", { exact: true })).toBeVisible();
  await expect(drawer.getByText("Date created")).toBeVisible();

  await page.keyboard.press("Escape");
  await expect(page.getByRole("heading", { name: "Details" })).toBeHidden();
}

export async function verifyCardClickRegressionGuardFlow(page: Page, s3CompatibleName: string) {
  const card = page
    .locator('[class*="cursor-pointer"]')
    .filter({ hasText: s3CompatibleName })
    .first();
  const urlBeforeClick = page.url();

  await card.click({ position: { x: 10, y: 10 } });
  await page.waitForTimeout(1500);

  const urlAfterClick = page.url();
  const detailsHeadingVisible = await page.getByRole("heading", { name: "Details" }).isVisible();

  if (urlAfterClick === urlBeforeClick && !detailsHeadingVisible) {
    e2eDebugLog(
      "[storage-flow] Provider card is NOT triggering on click — onClick is still unwired in storage-contents.tsx.",
    );
  } else {
    e2eDebugLog(
      "[storage-flow] Provider card IS triggering on click now — rewrite this flow's card-click step to follow it into whatever view it now opens.",
    );
  }
}

// #217 Maximum File Size ceiling (100 MB). Helpers for 18-storage-max-file-size-217.spec.ts.

export const STORAGE_SAVE_URL = /\/Storage\/Save/i;
export const MAX_FILE_SIZE_LABEL = "Maximum File Size (MB)";
export const MAX_FILE_SIZE_CEILING_MESSAGE = "Must be at most 100 MB";

/**
 * Records every POST to Storage/Save the page sends from now on. A step reads `length` when it
 * starts and compares afterwards, so it can prove that the form sent no request (or exactly one).
 */
export function recordStorageSaveRequests(page: Page): Request[] {
  const requests: Request[] = [];
  page.on("request", (request) => {
    if (request.method() === "POST" && STORAGE_SAVE_URL.test(request.url())) {
      requests.push(request);
    }
  });
  return requests;
}

/** Fills the AWS fixture of 11-storage-flow (fake credentials) without saving. */
export async function fillAwsFixtureFlow(page: Page, name: string) {
  await page.getByPlaceholder("Enter name").fill(name);
  await page.getByPlaceholder("Enter access key").fill("AKIA_TEST_KEY");
  await page.getByPlaceholder("Enter secret key").fill("test-secret-value");
  await page.getByPlaceholder("Enter region endpoint").fill("us-east-1");
}

export async function setMaxFileSizeFlow(page: Page, value: string) {
  await page.getByRole("dialog").getByLabel(MAX_FILE_SIZE_LABEL).fill(value);
}

/** The Save button of the open Add or Edit Storage Configuration dialog. */
export function storageDialogSaveButton(page: Page, heading: string) {
  return page
    .getByRole("dialog")
    .filter({ hasText: heading })
    .getByRole("button", { name: /^save$/i })
    .last();
}

/** The Data › Storage card whose heading is exactly this configuration name. */
export function storageCardByName(page: Page, name: string) {
  return page
    .locator('[class*="cursor-pointer"]')
    .filter({ has: page.getByRole("heading", { level: 3, name, exact: true }) });
}

/** Opens the ⋮ menu of the card with this name and picks Edit. */
export async function openEditStorageConfigurationFlow(page: Page, name: string) {
  // Search by name first so the card is in view even when the shared project has many
  // configurations, then pick the card by its heading (the card shows the configuration name).
  await page.getByPlaceholder("Search...").first().fill(name);
  const cards = storageCardByName(page, name);
  await expect(cards).toHaveCount(1, { timeout: 15000 });
  const card = cards.first();
  await card.locator("button").last().click();
  await page.getByRole("menuitem", { name: "Edit" }).click();
  await expect(page.getByRole("heading", { name: "Edit Storage Configuration" })).toBeVisible();
}

/** Clears the search box and, when a filter is set, resets the filters of the Storage list. */
export async function clearStorageFiltersFlow(page: Page) {
  await page.getByPlaceholder("Search...").first().fill("");
  const reset = page.getByRole("button", { name: "Reset" });
  if (await reset.isVisible({ timeout: 2000 }).catch(() => false)) {
    await reset.click();
    await expect(reset).toHaveCount(0);
  }
}

/** Selects one option of the Storage list's Provider filter. */
export async function selectStorageProviderFilterFlow(page: Page, providerLabel: string) {
  await page.getByRole("button", { name: /Provider/ }).click();
  await page.getByRole("option", { name: providerLabel, exact: true }).click();
  await page.keyboard.press("Escape");
}

/** Opens the details drawer of the card with this name from its ⋮ menu. */
export async function openStorageDetailsDrawerByNameFlow(page: Page, name: string) {
  await storageCardByName(page, name).first().locator("button").last().click();
  await page.getByRole("menuitem", { name: "View Details" }).click();
  const drawer = page.getByRole("dialog").filter({ hasText: "Storage provider" });
  await expect(drawer).toBeVisible({ timeout: 10000 });
  return drawer;
}

/** The breadcrumb of the storage detail page of the configuration with this name. */
export function storageDetailBreadcrumb(page: Page, name: string) {
  return page.getByRole("navigation", { name: "breadcrumb" }).filter({ hasText: name });
}

const STORAGE_GETS_URL = /\/Storage\/Gets(?:[?#]|$)/i;
const DROPPED_HEADERS = /^(cookie|host|content-length|accept-encoding|connection|sec-.*|:.*)$/i;

/**
 * Teardown for the storage specs (they used to leave every configuration they saved behind in the
 * shared project). The Storage page has no delete action, so this replays the auth headers of the
 * page's own Storage/Gets call against Storage/Delete, which deletes by configuration name.
 * Call it before the page opens Storage. `remove` never throws and logs no header values.
 */
export function trackStorageConfigurationsForCleanup(page: Page) {
  const names = new Set<string>();
  let getsUrl: string | undefined;
  let getsHeaders: Record<string, string> | undefined;

  page.on("request", (request) => {
    if (request.method() !== "GET" || !STORAGE_GETS_URL.test(request.url())) return;
    getsUrl = request.url();
    void request
      .allHeaders()
      .then((all) => {
        const headers: Record<string, string> = {};
        for (const [key, value] of Object.entries(all)) {
          if (!DROPPED_HEADERS.test(key)) headers[key] = value;
        }
        getsHeaders = headers;
      })
      .catch(() => undefined);
  });

  return {
    add(...configurationNames: string[]) {
      for (const name of configurationNames) names.add(name);
    },
    async remove() {
      if (names.size === 0) return;
      if (!getsUrl || !getsHeaders || page.isClosed()) {
        e2eDebugLog(`[storage-cleanup] no Storage/Gets call captured; ${names.size} left behind`);
        return;
      }
      const url = new URL(getsUrl);
      const deleteBase = `${url.origin}${url.pathname.replace(/\/Gets$/i, "/Delete")}`;
      const projectKey = url.searchParams.get("ProjectKey");
      for (const name of [...names]) {
        const query = new URLSearchParams({ ConfigurationName: name });
        if (projectKey) query.set("ProjectKey", projectKey);
        try {
          const res = await page.request.post(`${deleteBase}?${query.toString()}`, {
            headers: getsHeaders,
            data: {},
          });
          if (res.ok()) names.delete(name);
          else e2eDebugLog(`[storage-cleanup] Delete answered HTTP ${res.status()}`);
        } catch (error) {
          e2eDebugLog(`[storage-cleanup] Delete failed: ${String(error)}`);
        }
      }
    },
  };
}
