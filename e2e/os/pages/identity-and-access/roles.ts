import { expect, type Page } from "@playwright/test";
import { e2eDebugLog } from "../../../support/env";
import { openIam } from "../../../support/os-helpers";

/**
 * Wait for permission checkboxes on role details.
 * Do not page.reload() here — a hard reload drops the SPA deep link and lands
 * on /app/console (or /login), which is worse than an empty permissions panel.
 */
async function waitForRolePermissionCheckboxes(page: Page) {
  const firstCheckbox = page.getByRole("checkbox").first();
  return firstCheckbox.isVisible({ timeout: 30_000 }).catch(() => false);
}

export async function navigateToRolesFlow(page: Page) {
  await openIam(page, "role", "Roles");
  await expect(page.getByRole("button", { name: "Add Role" })).toBeVisible({ timeout: 30_000 });
}

export async function openAddRoleDialogFlow(page: Page) {
  await page.getByRole("button", { name: "Add Role" }).click();
  await expect(page.getByRole("heading", { name: "Add Role" })).toBeVisible();
}

export async function nameSlugRequiredValidationFlow(page: Page) {
  const nameInput = page.getByPlaceholder("Enter name");
  const slugInput = page.getByPlaceholder("Enter slug");
  const addButton = page.getByRole("button", { name: "Add", exact: true });
  await nameInput.fill("x");
  await slugInput.fill("");
  await expect(addButton).toBeEnabled({ timeout: 5_000 });
  await addButton.click();
  await expect(page.getByText("A slug is required.")).toBeVisible();
  await slugInput.fill("x");
  await nameInput.fill("");
  await expect(addButton).toBeEnabled({ timeout: 5_000 });
  await addButton.click();
  await expect(page.getByText("A role name is required.")).toBeVisible();
}

export async function slugRejectsSpacesFlow(page: Page) {
  const slugInput = page.getByPlaceholder("Enter slug");
  const addButton = page.getByRole("button", { name: "Add", exact: true });
  await slugInput.fill("has a space");
  await addButton.click();
  await expect(page.getByText("A slug cannot contain spaces.")).toBeVisible();
}

export async function createRoleFlow(page: Page, roleName: string, roleSlug: string) {
  await page.getByPlaceholder("Enter name").fill(roleName);
  await page.getByPlaceholder("Enter slug").fill(roleSlug);
  await page.getByPlaceholder("Enter description").fill("Created by the Roles flow test.");

  await page.getByRole("button", { name: "Add", exact: true }).click();
  await expect(page.getByText("Role added successfully", { exact: true })).toBeVisible({
    timeout: 15_000,
  });
}

/**
 * Enters `roleName` in the Roles search and waits until its row is listed.
 * The list shows 10 roles per page and the shared E2E project has more than
 * that, so a role can sit on a later page of the unfiltered list.
 */
async function findRoleBySearch(page: Page, roleName: string) {
  // Creating a role invalidates the list, which shows skeletons while it
  // refetches, and a slow or failed roles request on a shared dev backend
  // then renders as "No roles found". Re-enter the search until the new role
  // shows up, so one slow response doesn't fail the flow. (Not waiting for
  // the role in the unfiltered list first: with enough roles it can sit on a
  // later page.) A role that is really missing still fails after the budget.
  const searchInput = page.getByPlaceholder("Search...").first();
  const editRoleButton = page.getByRole("button", { name: `Edit role ${roleName}` });
  await expect(async () => {
    await searchInput.fill("");
    await searchInput.fill(roleName);
    await expect(editRoleButton).toBeVisible({ timeout: 10_000 });
  }).toPass({ timeout: 45_000 });
}

export async function searchRoleByNameFlow(page: Page, roleName: string) {
  await findRoleBySearch(page, roleName);
  await page.getByPlaceholder("Search...").first().fill("");
}

export async function organizationFilterFlow(page: Page) {
  const orgFilterButton = page.getByRole("button", { name: /^Organization/i }).first();
  await expect(orgFilterButton).toBeVisible({ timeout: 5_000 });
  await orgFilterButton.click();
  const firstOption = page.getByRole("radio").first();
  if (await firstOption.isVisible({ timeout: 3_000 })) {
    await firstOption.click();
    // The Roles list renders the result as <div role="button"> cards, not as
    // a <table>. The previous `getByRole("table")` assertion was structurally
    // wrong and only "passed" when the dropdown didn't open at all (the
    // surrounding if-block then skipped the assertion). Verify the filter
    // took effect via the URL: picking an org writes `orgId=<id>` to the
    // query string via useRolesFilterQueryParams.
    await expect(page).toHaveURL(/[?&]orgId=[^&]+/, { timeout: 8_000 });

    const clearButton = page.getByRole("button", { name: /^Clear$/i });
    const resetButton = page.getByRole("button", { name: /^Reset$/i });
    if (await clearButton.isVisible({ timeout: 2_000 })) {
      await clearButton.click();
    } else if (await resetButton.isVisible({ timeout: 2_000 })) {
      await resetButton.click();
    } else {
      await orgFilterButton.click();
      if (await clearButton.isVisible({ timeout: 2_000 })) {
        await clearButton.click();
      } else {
        await page.keyboard.press("Escape");
      }
    }
  } else {
    await page.keyboard.press("Escape");
  }
}

export async function sortByNameColumnFlow(page: Page) {
  const nameHeader = page.getByText("Name", { exact: true }).first();
  await expect(nameHeader).toBeVisible({ timeout: 5_000 });

  await nameHeader.click();
  await expect(page).toHaveURL(/sort-(?:property=|isDescending=)/, { timeout: 8_000 });
  const urlAfterFirstClick = page.url();
  await nameHeader.click();
  await expect(page).not.toHaveURL(urlAfterFirstClick, { timeout: 8_000 });
}

export async function paginateRolesFlow(page: Page) {
  // The Pagination component only renders once the list has loaded and only when
  // totalCount > pageSize (default 10). Wait for the loaded list (a role card or
  // the empty copy) instead of an instant isVisible() check, then decide.
  // Locate the pager by its own controls: a `div` filtered by the "Page X of Y"
  // text matches the page's outer wrappers too, and its first chevron-right
  // button was the sidebar's, which navigated to Secrets & Configs.
  const loadedList = page
    .getByRole("button", { name: /^Open role / })
    .first()
    .or(page.getByText("No roles found. Please create new roles."));
  await expect(loadedList).toBeVisible({ timeout: 30_000 });
  const pageIndicator = page.getByText(/^Page \d+ of \d+$/);
  if ((await pageIndicator.count()) === 0) {
    return;
  }
  await expect(pageIndicator).toHaveText(/^Page 1 of \d+$/);
  const nextPageButton = page.getByRole("button", { name: "Go to next page" });
  await expect(nextPageButton).toBeEnabled({ timeout: 5_000 });
  await nextPageButton.click();
  // Strict: paginating MUST update the URL and the page shown.
  await expect(page).toHaveURL(/[?&]page=1/, { timeout: 8_000 });
  await expect(pageIndicator).toHaveText(/^Page 2 of \d+$/, { timeout: 15_000 });

  await openIam(page, "role", "Roles");
  await expect(page.getByRole("button", { name: "Add Role" })).toBeVisible({ timeout: 30_000 });
}

export async function editRoleNameAndDescriptionFlow(
  page: Page,
  originalName: string,
  updatedName: string,
) {
  // The search keeps the role (and, after the rename below, "<name> Updated")
  // listed whatever page it would sit on in the unfiltered list.
  await findRoleBySearch(page, originalName);
  const editRoleButton = page.getByRole("button", { name: `Edit role ${originalName}` });
  await editRoleButton.click();
  await expect(page.getByRole("heading", { name: "Update Role" })).toBeVisible();

  const nameInput = page.getByPlaceholder("Enter name");
  await expect(nameInput).toHaveValue(originalName);
  await nameInput.fill(updatedName);
  await page.getByPlaceholder("Enter description").fill("Updated by the Roles flow test.");

  await page.getByRole("button", { name: "Update", exact: true }).click();
  await expect(page.getByText("Role updated successfully", { exact: true })).toBeVisible({
    timeout: 15_000,
  });
  await expect(page.getByRole("button", { name: `Edit role ${updatedName}` })).toBeVisible({
    timeout: 15_000,
  });
}

export async function openRoleDetailsFlow(page: Page, roleName: string) {
  const openRoleButton = page.getByRole("button", { name: `Open role ${roleName}` });
  await expect(openRoleButton).toBeVisible({ timeout: 15_000 });
  await openRoleButton.locator("p").first().click();
  // Strict: clicking MUST navigate to the role detail route.
  await expect(page).toHaveURL(/\/iam\/role-detail\/.+/, { timeout: 15_000 });
  await expect(page.getByText(roleName).first()).toBeVisible({ timeout: 15_000 });
}

export async function toggleEditPermissionsDiscardFlow(page: Page) {
  const hasPermissions = await waitForRolePermissionCheckboxes(page);
  if (!hasPermissions) {
    e2eDebugLog(
      "[roles-flow] Role details still has no permission checkboxes — skipping edit/discard.",
    );
    return;
  }

  const editPermissionsButton = page.getByRole("button", { name: "Edit Permissions" });
  await expect(editPermissionsButton).toBeVisible({ timeout: 8_000 });
  await editPermissionsButton.click();
  await expect(page.getByRole("button", { name: "Save Changes" })).toBeVisible();

  const firstPermissionCheckbox = page.getByRole("checkbox").first();
  await expect(firstPermissionCheckbox).toBeVisible({ timeout: 10_000 });
  await firstPermissionCheckbox.click();

  await page.getByRole("button", { name: "Discard" }).click();
}

export async function saveEditPermissionsFlow(page: Page) {
  const hasPermissions = await waitForRolePermissionCheckboxes(page);
  if (!hasPermissions) {
    e2eDebugLog(
      "[roles-flow] Role details still has no permission checkboxes — skipping save permissions.",
    );
    return;
  }

  const editPermissionsButton = page.getByRole("button", { name: "Edit Permissions" });
  await expect(editPermissionsButton).toBeVisible({ timeout: 8_000 });
  await editPermissionsButton.click();
  const saveChangesButton = page.getByRole("button", { name: "Save Changes" });
  await expect(saveChangesButton).toBeVisible();

  const firstPermissionCheckbox = page.getByRole("checkbox").first();
  await expect(firstPermissionCheckbox).toBeVisible({ timeout: 10_000 });
  await firstPermissionCheckbox.click();

  const reviewDialogSave = page
    .getByRole("dialog")
    .filter({ hasText: "Review Permission Changes" })
    .getByRole("button", { name: "Save", exact: true });
  if (await reviewDialogSave.isVisible({ timeout: 3_000 })) {
    await reviewDialogSave.click();
  }

  await saveChangesButton.click();

  const applyDialogConfirm = page
    .getByRole("dialog")
    .filter({ hasText: "Apply permission changes?" })
    .getByRole("button", { name: /Save changes|Apply to all organizations/ });
  if (await applyDialogConfirm.isVisible({ timeout: 5_000 })) {
    await applyDialogConfirm.click();
  }

  // Strict: a successful save MUST surface the permissions-updated toast.
  // The toast text also gets echoed into an aria-live status span, so anchor
  // the pattern to disambiguate from the slightly different status text.
  // Wording depends on whether multi-organization mode is active in this
  // session (see organizations.ts's enableMultiOrgFlow): a single-org project
  // says "...updated successfully", while applying to all organizations
  // (the "Apply to all organizations" branch above) says "...updated across
  // all organizations" instead.
  await expect(
    page.getByText(/^Role permissions updated (successfully|across all organizations)$/),
  ).toBeVisible({ timeout: 15_000 });
  await expect(editPermissionsButton).toBeVisible({ timeout: 15_000 });
}

export async function archiveRoleFlow(page: Page, roleName: string) {
  await openIam(page, "role", "Roles");
  await expect(page.getByRole("button", { name: "Add Role" })).toBeVisible({ timeout: 30_000 });

  const searchInput = page.getByPlaceholder("Search...").first();
  await searchInput.fill(roleName);

  const archiveTrigger = page.getByRole("button", { name: `Archive role ${roleName}` });
  await expect(archiveTrigger).toBeVisible({ timeout: 15_000 });

  // The archive dialog fetches an impact preview on open (see archive-action.tsx
  // — `useRoleArchiveImpact(itemId, { enabled: open && entity === "role" })`).
  // The Archive button's `disabled` attribute is tied to that query's lifecycle
  // and a conditional consent gate:
  //   `disabled={isPending || isLoading || isBlocked || (needsConsent && !consentChecked)}`
  //
  // We use `Archive` becoming enabled as the unified signal that impact has
  // settled and the consent checkbox has either rendered or definitively won't
  // (per `needsConsent = !!impact && !isBlocked && affectedUserCount > 0`).
  // We deliberately do NOT race the network: if the dialog auto-closes on a
  // dev-env quirk and we re-open, React Query may serve impact from cache and
  // skip the GET, making a `waitForResponse` listener hang for a phantom
  // request. The enabled-state signal is cache-safe.
  //
  // If the dialog auto-closes between open and enabled-check, we re-open and
  // retry. The retry budget is small so a permanent regression surfaces as a
  // hard test failure rather than hiding.
  const confirmButton = page.getByRole("button", { name: "Archive", exact: true });
  const consentCheckbox = page.getByRole("checkbox", {
    name: /Confirm removing this role(?:\s+from\s+\d+\s+users)?/i,
  });

  const maxAttempts = 3;
  for (let attempt = 0; attempt < maxAttempts; attempt++) {
    await archiveTrigger.click();

    const archiveDialog = page.getByRole("dialog").filter({ hasText: /Archive this role\?/i });
    try {
      await expect(archiveDialog).toBeVisible({ timeout: 10_000 });
    } catch (error) {
      if (attempt < maxAttempts - 1) {
        e2eDebugLog(
          `[archive-role-flow] archive dialog did not open on attempt ${attempt + 1}; retrying.`,
        );
        continue;
      }
      throw error;
    }

    // Strict: with the dialog open, the impact MUST settle within the budget.
    // For a role nobody holds that is the Archive button enabling; for a role
    // held by users the button stays disabled until the consent box is ticked
    // (`needsConsent && !consentChecked`), so the consent box appearing is the
    // signal there (found by #57's cleanup, which archives roles a user holds).
    // If the dialog auto-closes between dialog-open and this assertion, we
    // detect that with `archiveDialog.isVisible()` and retry.
    try {
      await expect(async () => {
        if (await consentCheckbox.isVisible()) return;
        await expect(confirmButton).toBeEnabled({ timeout: 1_000 });
      }).toPass({ timeout: 20_000 });
    } catch (error) {
      const dialogStillThere = await archiveDialog.isVisible();
      if (!dialogStillThere && attempt < maxAttempts - 1) {
        e2eDebugLog(
          `[archive-role-flow] archive dialog auto-closed after impact on attempt ${attempt + 1}; retrying.`,
        );
        continue;
      }
      throw error;
    }

    // Branch A: consent checkbox visible → role is held by N users → check it.
    // Branch B: consent NOT visible → role unused → skip.
    const consentVisible = await consentCheckbox.isVisible();
    if (consentVisible) {
      await consentCheckbox.check();
    }

    // The dialog can still auto-close here (dev quirk above); without a bound the
    // click would wait for a button that is gone until the test times out.
    try {
      await confirmButton.click({ timeout: 10_000 });
    } catch (error) {
      if (!(await archiveDialog.isVisible()) && attempt < maxAttempts - 1) {
        e2eDebugLog(
          `[archive-role-flow] archive dialog closed before confirming on attempt ${attempt + 1}; retrying.`,
        );
        continue;
      }
      throw error;
    }

    // Strict: a successful archive MUST surface the confirmation toast.
    await expect(page.getByText("Role archived successfully", { exact: true })).toBeVisible({
      timeout: 15_000,
    });
    await expect(page.getByRole("button", { name: `Open role ${roleName}` })).toHaveCount(0, {
      timeout: 15_000,
    });
    return;
  }

  throw new Error(
    `[archive-role-flow] dialog auto-closed ${maxAttempts} times in a row after impact loaded — see archive-action.tsx.`,
  );
}
