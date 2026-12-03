import { expect, type Browser, type Page, type TestInfo } from "@playwright/test";
import { callMailApi, type MailApi } from "../email-management/mail-template-subject";
import { notifications } from "../identity-and-access/user-status";
import { openEmailPageWithApi } from "./assign-templates";
import {
  cardTrigger,
  chooseFromConfigMenu,
  configMenuButton,
  dialogSelect,
  keepOrganizationDefaultUnticked,
  openAddEmailConfigDialogFlow,
} from "./email";

/**
 * blocks-os-net-react#225 §10: the project default, the configuration every organization without a
 * default of its own sends through before the seeded platform default. The fixtures are an outbound
 * and an inbound Gmail configuration named `E2E PD <timestamp>`; they are never used to send. The
 * shared `test` project's own project default (`previous`) is put back in `afterAll`.
 */
export const FIXTURE_PREFIX = "E2E PD";

export type ProjectDefaultFixtures = { outbound: string; inbound: string };

export function projectDefaultFixtureNames(stamp = Date.now()): ProjectDefaultFixtures {
  return {
    outbound: `${FIXTURE_PREFIX} ${stamp}`,
    inbound: `${FIXTURE_PREFIX} inbound ${stamp}`,
  };
}

const SET_ITEM = "Set as project default";
const REMOVE_ITEM = "Remove as project default";
const PROJECT_DEFAULT_CHIP = "PROJECT DEFAULT";
const PLATFORM_DEFAULT_CHIP = "PLATFORM DEFAULT";
const NO_PROJECT_DEFAULT_BANNER = /^No project default yet\./;

type ConfigRow = {
  itemId: string;
  name?: string;
  configurationName?: string;
  isProjectFallback?: boolean;
};

async function listConfigurations(page: Page, api: MailApi): Promise<ConfigRow[]> {
  const result = await callMailApi(page, api, "GET", "Gets?pageNumber=1&pageSize=100");
  const json = result.json as unknown;
  const data = (json as { data?: unknown } | null)?.data;
  return (Array.isArray(json) ? json : Array.isArray(data) ? data : []) as ConfigRow[];
}

const nameOf = (row: ConfigRow) => row.name ?? row.configurationName ?? "";

/** Opens the Email page; keeps the console's own Mail/Gets request for API calls. */
export async function openProjectDefaultPage(page: Page): Promise<MailApi> {
  return openEmailPageWithApi(page);
}

/** §10 step 2: the configuration that is the project default before the test, if any. */
export async function recordPreviousProjectDefault(page: Page, api: MailApi) {
  const previous = (await listConfigurations(page, api)).find((row) => row.isProjectFallback);
  if (previous) {
    // Its card says so too (H5).
    await expect(cardTrigger(page, nameOf(previous))).toHaveAccessibleName(
      new RegExp(` ${PROJECT_DEFAULT_CHIP}$`),
      { timeout: 15_000 },
    );
  }
  return previous ? nameOf(previous) : undefined;
}

async function openMenu(page: Page, configName: string) {
  const menuButton = configMenuButton(page, configName);
  await expect(menuButton).toBeVisible({ timeout: 15_000 });
  await menuButton.click();
  await expect(page.getByRole("menuitem").first()).toBeVisible();
}

async function closeMenu(page: Page) {
  await page.keyboard.press("Escape");
  await expect(page.getByRole("menuitem")).toHaveCount(0);
}

/** §10 step 3 (H5, C13): the seeded record is the platform default and can't be the project default. */
export async function verifyPlatformDefaultCardFlow(page: Page) {
  await expect(cardTrigger(page, "Default")).toHaveAccessibleName(
    new RegExp(`^Default( ORG DEFAULT)? ${PLATFORM_DEFAULT_CHIP}$`),
    { timeout: 15_000 },
  );
  await openMenu(page, "Default");
  await expect(page.getByRole("menuitem", { name: SET_ITEM, exact: true })).toHaveCount(0);
  await expect(page.getByRole("menuitem", { name: REMOVE_ITEM, exact: true })).toHaveCount(0);
  await closeMenu(page);
}

/** §10 step 4: the outbound Gmail fixture (fixed host and port), saved without project default. */
export async function addOutboundFixtureFlow(page: Page, configName: string) {
  await openAddEmailConfigDialogFlow(page);
  await dialogSelect(page, 1).click();
  await page.getByRole("option", { name: "Gmail" }).click();
  await page.getByPlaceholder("Enter name").fill(configName);
  await page.getByPlaceholder("Enter sender name").fill("E2E Sender");
  await page.getByPlaceholder("Enter sender address").fill("e2e-pd@example.com");
  await page.getByPlaceholder("Enter sender username").fill("e2e-pd@example.com");
  await page.getByPlaceholder("Enter Google app password").fill("e2e-dummy-password");
  await keepOrganizationDefaultUnticked(page);
  await expect(
    page.getByRole("dialog").getByRole("checkbox", { name: "Use as project default" }),
  ).toHaveAttribute("data-state", "unchecked");
  const save = page.getByRole("button", { name: "Save", exact: true });
  await expect(save).toBeEnabled({ timeout: 10_000 });
  await save.click();
  await expect(configMenuButton(page, configName)).toBeVisible({ timeout: 15_000 });
}

/** §10 step 5 (H13): with no project default the page says the platform default is used. */
export async function verifyNoProjectDefaultBannerFlow(page: Page) {
  await expect(page.getByRole("alert").filter({ hasText: NO_PROJECT_DEFAULT_BANNER })).toBeVisible({
    timeout: 15_000,
  });
}

/** Whether a card's title row carries the PROJECT DEFAULT chip. */
export async function expectProjectDefaultChip(page: Page, configName: string, shown: boolean) {
  const name = new RegExp(` ${PROJECT_DEFAULT_CHIP}$`);
  const trigger = cardTrigger(page, configName);
  if (shown) {
    await expect(trigger).toHaveAccessibleName(name, { timeout: 15_000 });
  } else {
    await expect(trigger).not.toHaveAccessibleName(name, { timeout: 15_000 });
  }
}

/** §10 step 6 (H1): ⋮ › Set as project default; the toast names it and the chip appears. */
export async function setAsProjectDefaultFlow(page: Page, configName: string) {
  await chooseFromConfigMenu(page, configName, SET_ITEM);
  await expect(
    notifications(page).getByText(`${configName} is now the project default.`, { exact: true }),
  ).toBeVisible({ timeout: 15_000 });
  await expectProjectDefaultChip(page, configName, true);
}

/** §10 step 7 (H2, H5): after a reload only the fixture is the project default, and no banner shows. */
export async function verifyOnlyProjectDefaultAfterReloadFlow(page: Page, configName: string) {
  await page.reload();
  await expectProjectDefaultChip(page, configName, true);
  await expect(
    page.getByRole("button", { name: new RegExp(` ${PROJECT_DEFAULT_CHIP}$`) }),
  ).toHaveCount(1);
  await expect(page.getByRole("alert").filter({ hasText: NO_PROJECT_DEFAULT_BANNER })).toHaveCount(
    0,
  );
}

/** §10 step 8 (H4, §4 checkbox initial value): the edit form shows the stored mark. */
export async function verifyEditCheckboxCheckedFlow(page: Page, configName: string) {
  await chooseFromConfigMenu(page, configName, "Edit");
  await expect(page.getByRole("heading", { name: "Edit Configuration" })).toBeVisible();
  await expect(
    page.getByRole("dialog").getByRole("checkbox", { name: "Use as project default" }),
  ).toHaveAttribute("data-state", "checked");
  await page.getByRole("button", { name: "Cancel" }).click();
  await expect(page.getByRole("heading", { name: "Edit Configuration" })).toHaveCount(0);
}

/** §10 step 9 (H3): ⋮ › Remove as project default; the toast names it and the chip goes. */
export async function removeAsProjectDefaultFlow(page: Page, configName: string) {
  await chooseFromConfigMenu(page, configName, REMOVE_ITEM);
  await expect(
    notifications(page).getByText(`${configName} is no longer the project default.`, {
      exact: true,
    }),
  ).toBeVisible({ timeout: 15_000 });
  await expectProjectDefaultChip(page, configName, false);
}

/** §10 step 10 (H4): ticking "Use as project default" in Edit and saving makes it the project default. */
export async function setProjectDefaultInEditFormFlow(page: Page, configName: string) {
  await chooseFromConfigMenu(page, configName, "Edit");
  await expect(page.getByRole("heading", { name: "Edit Configuration" })).toBeVisible();
  const option = page.getByRole("dialog").getByRole("checkbox", { name: "Use as project default" });
  await expect(option).toHaveAttribute("data-state", "unchecked");
  await option.click();
  await expect(option).toHaveAttribute("data-state", "checked");
  // The app password is entered again, as the other email edit flows do.
  await page.getByPlaceholder("Enter Google app password").fill("e2e-dummy-password");
  const update = page.getByRole("button", { name: "Update Changes" });
  await expect(update).toBeEnabled({ timeout: 10_000 });
  await update.click();
  await expect(page.getByText("Configuration updated successfully.", { exact: true })).toBeVisible({
    timeout: 15_000,
  });
  await expectProjectDefaultChip(page, configName, true);
}

/** §10 step 11 (C13): an inbound Gmail configuration offers no project-default item; then it is deleted. */
export async function inboundHasNoProjectDefaultItemFlow(page: Page, configName: string) {
  await openAddEmailConfigDialogFlow(page);
  await dialogSelect(page, 0).click();
  await page.getByRole("option", { name: "Inbound" }).click();
  await dialogSelect(page, 1).click();
  await page.getByRole("option", { name: "Gmail" }).click();
  await page.getByPlaceholder("Enter name").fill(configName);
  await page.getByPlaceholder("Enter username").fill("e2e-pd@example.com");
  await page.getByPlaceholder("Enter Google app password").fill("e2e-dummy-password");
  // C13: the form never offers the project default for an inbound configuration.
  await expect(
    page.getByRole("dialog").getByRole("checkbox", { name: "Use as project default" }),
  ).toHaveCount(0);
  const save = page.getByRole("button", { name: "Save", exact: true });
  await expect(save).toBeEnabled({ timeout: 10_000 });
  await save.click();

  await openMenu(page, configName);
  await expect(page.getByRole("menuitem", { name: "Edit", exact: true })).toBeVisible();
  await expect(page.getByRole("menuitem", { name: SET_ITEM, exact: true })).toHaveCount(0);
  await expect(page.getByRole("menuitem", { name: REMOVE_ITEM, exact: true })).toHaveCount(0);
  await closeMenu(page);

  await chooseFromConfigMenu(page, configName, "Delete");
  await page.getByRole("button", { name: "Delete Configuration" }).click();
  await expect(configMenuButton(page, configName)).toHaveCount(0, { timeout: 15_000 });
}

/** §10 step 12 (H14): deleting the project default warns first, then removes the card. */
export async function deleteProjectDefaultWithWarningFlow(page: Page, configName: string) {
  await chooseFromConfigMenu(page, configName, "Delete");
  await expect(page.getByRole("heading", { name: "Delete configuration" })).toBeVisible();
  await expect(
    page
      .getByRole("dialog")
      .getByText(
        `${configName} is the project default. After it's deleted, organizations without a default of their own send through the platform default until you pick another project default.`,
        { exact: true },
      ),
  ).toBeVisible({ timeout: 15_000 });
  await page.getByRole("button", { name: "Delete Configuration" }).click();
  await expect(configMenuButton(page, configName)).toHaveCount(0, { timeout: 15_000 });
}

/**
 * §10 cleanup, in `afterAll` (also after a failure), on a page of its own: every remaining `E2E PD`
 * configuration is deleted, and `previous` is made the project default again through its ⋮ menu,
 * so the shared `test` project ends as it started.
 */
export async function restoreProjectDefaultState(
  browser: Browser,
  testInfo: TestInfo,
  previous: string | undefined,
) {
  const { storageState, viewport, baseURL } = testInfo.project.use;
  const context = await browser.newContext({ storageState, viewport, baseURL });
  try {
    const page = await context.newPage();
    const api = await openProjectDefaultPage(page);
    for (const row of await listConfigurations(page, api)) {
      if (nameOf(row).startsWith(`${FIXTURE_PREFIX} `)) {
        await callMailApi(
          page,
          api,
          "DELETE",
          `Delete?configurationId=${encodeURIComponent(row.itemId)}`,
        );
      }
    }
    if (!previous) return;

    await page.reload();
    const current = (await listConfigurations(page, api)).find((row) => row.isProjectFallback);
    if (current && nameOf(current) === previous) return;
    await setAsProjectDefaultFlow(page, previous);
  } finally {
    await context.close();
  }
}
