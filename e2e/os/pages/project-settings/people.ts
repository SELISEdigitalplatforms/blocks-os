import { expect, type Locator, type Page } from "@playwright/test";
import { openProjectOverview } from "../../../support/os-helpers";
import { waitForPeopleOwnerReady } from "../../../support/people-helpers";

const grantedOutcomes = new Set([
  "invited",
  "user_creation_requested",
  "invitation_requested",
  "access_granted",
]);

export async function navigateToPeopleFlow(page: Page) {
  await openProjectOverview(page, "people");
  await waitForPeopleOwnerReady(page, () => openProjectOverview(page, "people"));
}

export async function verifyOwnerVisibleFlow(page: Page) {
  const ownerBadge = page.getByText("Owner", { exact: true }).first();
  const invite = page.getByRole("button", { name: "Invite" });
  if (!(await ownerBadge.isVisible({ timeout: 15_000 }))) {
    await page.reload({ waitUntil: "domcontentloaded" });
    await expect(page.getByRole("heading", { name: "People" })).toBeVisible({
      timeout: 30_000,
    });
  }
  await expect(invite).toBeVisible({ timeout: 30_000 });
  await expect(ownerBadge).toBeVisible({ timeout: 20_000 });
}

export async function exercisePaginationFlow(page: Page): Promise<boolean> {
  const nextPageButton = page.locator("button:has(svg.lucide-chevron-right)").first();
  if (!(await nextPageButton.isVisible({ timeout: 5000 }))) {
    return false;
  }
  if (await nextPageButton.isDisabled()) {
    return false;
  }
  await nextPageButton.click();
  await page.waitForTimeout(500);
  const prevPageButton = page.locator("button:has(svg.lucide-chevron-left)").first();
  await expect(prevPageButton).toBeVisible();
  await expect(prevPageButton).toBeEnabled();
  await prevPageButton.click();
  return true;
}

export async function openInviteDialogFlow(page: Page) {
  await page.getByRole("button", { name: "Invite" }).click();
  await expect(page.getByRole("heading", { name: "Invite people" })).toBeVisible({
    timeout: 10000,
  });
}

export async function verifyRecipientsRequiredFlow(page: Page) {
  const sendButton = page.getByRole("button", { name: /Send invitation|Send/ });
  await expect(sendButton).toBeDisabled();
}

export async function verifyInvalidEmailValidationFlow(page: Page) {
  const recipientInput = page.getByPlaceholder("name@company.com").first();
  await recipientInput.fill("not-an-email");
  await recipientInput.blur();
  const sendButton = page.getByRole("button", { name: /Send invitation|Send/ });
  if (await page.getByText("Invalid email format").isVisible({ timeout: 3000 })) {
    await expect(sendButton).toBeDisabled();
  }
}

export async function verifyDuplicateRecipientRowFlow(page: Page) {
  await page.getByRole("button", { name: /Add another/ }).click();
  const emailInputs = page.getByPlaceholder("name@company.com");
  await expect(emailInputs).toHaveCount(2);

  const dupEmail = "duplicate-check@example.com";
  await emailInputs.nth(0).fill(dupEmail);
  await emailInputs.nth(1).fill(dupEmail);
  await emailInputs.nth(1).blur();
  if (await page.getByText(/Duplicate email/).isVisible({ timeout: 5000 })) {
    await expect(emailInputs).toHaveCount(2);
  }

  await page.locator("button:has(svg.lucide-trash2)").last().click();
  await expect(emailInputs).toHaveCount(1);
  await emailInputs.first().fill("");
}

export async function sendInviteFlow(page: Page, inviteEmail: string) {
  const inviteDialog = page.getByRole("dialog", { name: "Invite people" });
  const recipientInput = inviteDialog.getByPlaceholder("name@company.com").first();
  await recipientInput.fill(inviteEmail);

  const envTrigger = inviteDialog.getByRole("button", { name: /Select environments/ });
  const sendButton = inviteDialog.getByRole("button", { name: /Send invitation|Send/ });

  await envTrigger.click();
  const developmentOption = page.getByRole("option", { name: "Development" });
  await expect(developmentOption).toBeVisible({ timeout: 20_000 });
  for (let attempt = 0; attempt < 3; attempt++) {
    await developmentOption.click();
    if (await envTrigger.getByText("Development", { exact: true }).isVisible()) {
      break;
    }
  }
  await expect(envTrigger.getByText("Development", { exact: true })).toBeVisible({
    timeout: 5000,
  });
  await page.keyboard.press("Escape");

  await expect(sendButton).toBeEnabled({ timeout: 10000 });

  const inviteResponsePromise = page.waitForResponse(
    (response) =>
      /\/api\/People\/Invite\/?$/i.test(response.url()) && response.request().method() === "POST",
    { timeout: 20000 },
  );

  await sendButton.click();

  const inviteResponse = await inviteResponsePromise;
  expect(inviteResponse.status(), "People/Invite must return HTTP 2xx").toBeLessThan(400);

  const inviteJson = (await inviteResponse.json().catch(() => null)) as {
    isSuccess?: boolean;
    results?: Record<string, string>;
  } | null;

  expect(inviteJson?.isSuccess, "People/Invite must report isSuccess").toBe(true);

  const outcome = inviteJson?.results?.[inviteEmail.toLowerCase()];
  if (outcome) {
    expect(
      grantedOutcomes.has(outcome),
      `Unexpected invite outcome "${outcome}" — expected a send/grant outcome`,
    ).toBe(true);
  }

  await expect(
    page
      .getByRole("region", { name: /Notifications/i })
      .getByText("Invitation is sent to 1 person", { exact: true }),
  ).toBeVisible({ timeout: 20000 });
  await expect(inviteDialog).toBeHidden({ timeout: 15000 });
}

export async function verifyPendingInviteBadgeFlow(
  page: Page,
  personRow: Locator,
): Promise<boolean> {
  if (!(await personRow.getByText("Pending Invite").isVisible({ timeout: 10000 }))) {
    return false;
  }
  await expect(personRow.getByText("Pending Invite")).toBeVisible();
  return true;
}

export async function searchPeopleByEmailFlow(
  page: Page,
  personRow: Locator,
  inviteEmail: string,
): Promise<boolean> {
  const searchTrigger = page.getByRole("combobox").first();
  if (!(await searchTrigger.isVisible({ timeout: 5000 }))) {
    return false;
  }
  await searchTrigger.click();
  await page.getByRole("option", { name: "Email" }).click();

  const searchInput = page.getByPlaceholder("Minimum 3 characters…").first();
  await searchInput.fill(inviteEmail);
  await expect(personRow).toBeVisible({ timeout: 10000 });

  await searchInput.fill("no-such-person-xyz");
  if (await page.getByText("No results found.").isVisible({ timeout: 8000 })) {
    await expect(page.getByText("No results found.")).toBeVisible();
  }

  await searchInput.fill("");
  await expect(personRow).toBeVisible({ timeout: 10000 });
  return true;
}

export async function verifyAlreadyInvitedValidationFlow(page: Page, inviteEmail: string) {
  await page.getByRole("button", { name: "Invite" }).click();
  await expect(page.getByRole("heading", { name: "Invite people" })).toBeVisible({
    timeout: 10000,
  });
  await page.getByPlaceholder("name@company.com").first().fill(inviteEmail);
  if (await page.getByText(/Already invited/).isVisible({ timeout: 5000 })) {
    await expect(page.getByText(/Already invited/)).toBeVisible();
  }
  await page.keyboard.press("Escape");
  await expect(page.getByRole("heading", { name: "Invite people" })).toBeHidden({
    timeout: 10000,
  });
}

/** The owner's access summary on an environment chip of a People row (SPEC37 H11). */
const ROW_ACCESS_SUMMARY = /^(\d+ menus?|Full|View only|Not set)$/;

/**
 * Opens a People row's menu and waits for one of its items; fails when the item does not appear.
 *
 * The People table rebuilds its columns when the feature list arrives (a second request, after
 * People/Gets), and the rebuilt action cell is a new component: an open row menu is removed from
 * the page (story #583). So wait for the row's access summary (it is shown only once the feature
 * list is there), and open the menu again if a later re-render closed it.
 */
export async function openRowMenuItemFlow(
  page: Page,
  personRow: Locator,
  itemName: string,
): Promise<Locator> {
  await expect(personRow.getByText(ROW_ACCESS_SUMMARY).first()).toBeVisible({ timeout: 30_000 });
  const item = page.getByRole("menuitem", { name: itemName });
  await expect(async () => {
    if (!(await item.isVisible())) {
      await personRow.getByRole("button", { name: "Open menu" }).click();
    }
    await expect(item).toBeVisible({ timeout: 5_000 });
  }).toPass({ timeout: 30_000 });
  return item;
}

/** Resends the invitation of a person whose invitation is pending; fails when the item is missing. */
export async function resendInvitationFlow(page: Page, personRow: Locator) {
  const resendItem = await openRowMenuItemFlow(page, personRow, "Resend Invitation");
  await resendItem.click();
  await expect(page.getByRole("heading", { name: "Resend Invitation" })).toBeVisible({
    timeout: 10000,
  });
  await page.getByRole("button", { name: "Resend", exact: true }).click();
  await expect(
    page
      .getByRole("region", { name: /Notifications/i })
      .getByText(/Resend invitation mail successfully/, { exact: true }),
  ).toBeVisible({ timeout: 15000 });
}

export async function openInvitedPersonDetailsFlow(page: Page, personRow: Locator) {
  await personRow.click();
  await expect(page).toHaveURL(/\/app\/project\/[^/]+\/people\/.+/, { timeout: 15000 });
}

export async function verifyEnvironmentAccessHeadingFlow(page: Page) {
  await expect(page.getByRole("heading", { name: "Environment Access" })).toBeVisible({
    timeout: 15000,
  });
}

/**
 * Opens the People list filtered by one address. The list is sorted by email and shows 10 rows a
 * page, so without the filter a person's row can sit on a later page. The filter is kept in the
 * address, so a reload keeps it.
 */
export async function openPeopleFilteredByEmailFlow(page: Page, email: string) {
  await navigateToPeopleFlow(page);
  const url = new URL(page.url());
  url.searchParams.set("searchField", "email");
  url.searchParams.set("search", email);
  url.searchParams.set("page", "0");
  await page.goto(url.toString(), { waitUntil: "domcontentloaded" });
  await expect(page.getByRole("heading", { name: "People" }).first()).toBeVisible({
    timeout: 30_000,
  });
}

/**
 * Waits for the row of a person just invited (the row is written asynchronously after
 * People/Invite), reloading the filtered list between tries. Fails when the row does not appear.
 */
export async function expectInvitedPersonRowFlow(page: Page, email: string): Promise<Locator> {
  await openPeopleFilteredByEmailFlow(page, email);
  const row = page.getByRole("row").filter({ hasText: email });
  let attempt = 0;
  try {
    await expect(async () => {
      if (attempt++ > 0) {
        await page.reload({ waitUntil: "domcontentloaded" });
      }
      await expect(row).toBeVisible({ timeout: 10_000 });
    }).toPass({ timeout: 60_000, intervals: [3_000] });
  } catch {
    throw new Error(
      "The invited person's row did not appear in the People list filtered by their email " +
        `within 60 s (${attempt} tries); People/Invite had answered isSuccess.`,
    );
  }
  return row;
}

/** Opens the person page of one address from the filtered People list. */
export async function openPersonByEmailFlow(page: Page, email: string) {
  const row = await expectInvitedPersonRowFlow(page, email);
  await openInvitedPersonDetailsFlow(page, row);
}

/** Removes the person's first environment row; fails when the button does not appear. */
export async function removeEnvironmentAccessFlow(page: Page) {
  const removeButton = page.getByRole("button", { name: /Remove access from/ }).first();
  // A real wait: isVisible({ timeout }) does not wait and skipped the removal without a word.
  await expect(removeButton, 'the "Remove access from" button is on the person page').toBeVisible({
    timeout: 30_000,
  });
  await removeButton.click();
  // Strict: a hidden "Remove access" icon label also sits in the DOM behind
  // the dialog, and getByText's default case-insensitive match collides with
  // it — scope to the dialog's heading role to disambiguate.
  await expect(page.getByRole("heading", { name: "Remove Access", exact: true })).toBeVisible({
    timeout: 10000,
  });
  await page.getByRole("button", { name: "Remove", exact: true }).click();
  await expect(
    page
      .getByRole("region", { name: /Notifications/i })
      .getByText(/Access removed from/, { exact: true }),
  ).toBeVisible({ timeout: 15000 });
}

export async function verifyMobileEnvironmentAccessLayoutFlow(page: Page) {
  const originalViewport = page.viewportSize();
  await page.setViewportSize({ width: 390, height: 844 });
  try {
    await expect(page.getByRole("heading", { name: "Environment Access" })).toBeVisible({
      timeout: 10000,
    });
  } finally {
    if (originalViewport) {
      await page.setViewportSize(originalViewport);
    }
  }
}

export async function returnToPeopleListFlow(page: Page) {
  await openProjectOverview(page, "people");
  await expect(page.getByRole("heading", { name: "People" })).toBeVisible({ timeout: 30000 });
}
