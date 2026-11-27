import { expect, type Locator, type Page } from "@playwright/test";
import { createRoleFlow, openAddRoleDialogFlow } from "./roles";
import { assertAccessTabLandingFlow } from "./users";

/**
 * #56/#57: a user may hold more than five roles. The Manage roles picker no longer disables the
 * remaining checkboxes at five, its badge counts without a "/5" maximum, and the Access tab pages
 * through the saved roles five at a time. Permissions keep their cap of five.
 */

/** Any wording of the removed five-role cap (#57 H9). */
const ROLE_CAP_TEXT = /maximum of 5|Maximum 5|\/5 selected|out of 5/;

const manageRolesDialog = (page: Page): Locator =>
  page.getByRole("dialog").filter({ has: page.getByRole("heading", { name: "Manage roles" }) });

/** The live count badge in the dialog header (`aria-live="polite"`). */
const selectedBadge = (page: Page): Locator =>
  manageRolesDialog(page)
    .locator('[aria-live="polite"]')
    .filter({ hasText: /^\d+ selected$/ });

const successToast = (page: Page): Locator =>
  page
    .getByRole("region", { name: /Notifications/i })
    .getByText("Roles and permissions updated successfully", { exact: true });

/** The run's role names, R1..R7, and their slugs (`e2e56_<rid>_r1`..). */
export function capRoles(rid: string | number, count = 7) {
  return Array.from({ length: count }, (_, i) => ({
    name: `E2E56 ${rid} R${i + 1}`,
    slug: `e2e56_${rid}_r${i + 1}`,
  }));
}

/**
 * #57 §10 step 1: creates each role through Add Role. The previous role's success toast is still
 * on screen when the next one is saved, so the dialog closing (it only closes on success) is what
 * proves each save; `onCreated` records it for cleanup.
 */
export async function createRunRolesFlow(
  page: Page,
  roles: { name: string; slug: string }[],
  onCreated: (name: string) => void,
) {
  const addRoleHeading = page.getByRole("heading", { name: "Add Role" });
  for (const role of roles) {
    await openAddRoleDialogFlow(page);
    await createRoleFlow(page, role.name, role.slug);
    await expect(addRoleHeading).toBeHidden({ timeout: 15_000 });
    onCreated(role.name);
  }
}

/** Opens Manage Roles and returns the badge's initial count `k` (#57 §10 step 3). */
export async function openManageRolesAndReadCountFlow(page: Page): Promise<number> {
  const manageRolesButton = page.getByRole("button", { name: "Manage Roles" });
  await expect(manageRolesButton).toBeVisible({ timeout: 15_000 });
  await manageRolesButton.click();
  await expect(manageRolesDialog(page)).toBeVisible({ timeout: 10_000 });

  await expect(selectedBadge(page)).toBeVisible();
  const text = (await selectedBadge(page).textContent()) ?? "";
  return Number(/^(\d+) selected$/.exec(text.trim())?.[1] ?? Number.NaN);
}

/**
 * Types the run's prefix in "Search by role name" and waits until exactly the run's `count` roles
 * are listed: the unfiltered first page can already show R1 and R2 before the debounced search
 * lands, and clicking into that list would race its re-render.
 */
export async function searchRunRolesFlow(page: Page, prefix: string, count: number) {
  const dialog = manageRolesDialog(page);
  await dialog.getByPlaceholder("Search by role name").fill(prefix);
  // Each checkbox is named "Select {name}" or, once checked, "Deselect {name}".
  await expect(
    dialog.getByRole("checkbox", {
      // Substring "<prefix> R" matches both names (no RegExp from input: OpenGrep detect-non-literal-regexp).
      name: `${prefix} R`,
    }),
  ).toHaveCount(count, { timeout: 20_000 });
  await expect(dialog.getByRole("checkbox")).toHaveCount(count);
}

/**
 * #57 H1, H5, H2, H3, H9: checks every role one at a time. Each checkbox, the sixth and seventh
 * too, is enabled before it is clicked; the badge then counts them all with no maximum.
 */
export async function checkAllRunRolesFlow(page: Page, roleNames: string[], initialCount: number) {
  const dialog = manageRolesDialog(page);
  for (const name of roleNames) {
    const checkbox = dialog.getByRole("checkbox", { name: `Select ${name}`, exact: true });
    await expect(checkbox).toBeEnabled();
    await checkbox.click();
    await expect(
      dialog.getByRole("checkbox", { name: `Deselect ${name}`, exact: true }),
    ).toBeChecked();
  }

  const total = initialCount + roleNames.length;
  await expect(selectedBadge(page)).toHaveText(`${total} selected`);
  await expect(selectedBadge(page)).toHaveAttribute("aria-label", `${total} roles selected`);
  await expect(dialog.getByText(ROLE_CAP_TEXT)).toHaveCount(0);
}

/** #57 H4: Add saves the selection through `users/access`. */
export async function addRolesAndExpectSuccessFlow(page: Page) {
  await manageRolesDialog(page).getByRole("button", { name: "Add", exact: true }).click();
  await expect(successToast(page)).toBeVisible({ timeout: 15_000 });
  await expect(manageRolesDialog(page)).toBeHidden({ timeout: 10_000 });
}

/** #57 H10: after a reload, the Access tab pages the saved roles five at a time. */
export async function verifyAccessRolesPagedFlow(page: Page, total: number) {
  await page.reload({ waitUntil: "domcontentloaded" });
  await assertAccessTabLandingFlow(page);
  await page.getByRole("tab", { name: "Access" }).click();
  await expect(page.getByText(`Showing 1 to 5 of ${total} roles`, { exact: true })).toBeVisible({
    timeout: 20_000,
  });
  await expect(page.getByRole("button", { name: "Go to next page" }).first()).toBeVisible();
}

/** #57 §10 step 7: reopening the picker shows every saved role checked. */
export async function verifyRunRolesCheckedFlow(page: Page, roleNames: string[]) {
  const dialog = manageRolesDialog(page);
  for (const name of roleNames) {
    await expect(
      dialog.getByRole("checkbox", { name: `Deselect ${name}`, exact: true }),
    ).toBeChecked();
  }
}

/** #57 H6: removing one role saves, and the reopened badge counts one less. */
export async function uncheckRoleAndSaveFlow(page: Page, roleName: string) {
  const dialog = manageRolesDialog(page);
  await dialog.getByRole("checkbox", { name: `Deselect ${roleName}`, exact: true }).click();
  await expect(
    dialog.getByRole("checkbox", { name: `Select ${roleName}`, exact: true }),
  ).not.toBeChecked();
  await addRolesAndExpectSuccessFlow(page);
}

export async function expectSelectedCountFlow(page: Page, count: number) {
  await expect(selectedBadge(page)).toHaveText(`${count} selected`);
  await expect(selectedBadge(page)).toHaveAttribute("aria-label", `${count} roles selected`);
}

export async function closeManageRolesFlow(page: Page) {
  await manageRolesDialog(page).getByRole("button", { name: "Cancel" }).click();
  await expect(manageRolesDialog(page)).toBeHidden({ timeout: 10_000 });
}

/** #57 C6: permissions keep their cap of five, and the Manage permissions dialog still says so. */
export async function verifyPermissionCapKeptFlow(page: Page) {
  await page.getByRole("button", { name: "Manage Permissions" }).click();
  const dialog = page
    .getByRole("dialog")
    .filter({ has: page.getByRole("heading", { name: "Manage permissions" }) });
  await expect(dialog).toBeVisible({ timeout: 10_000 });
  await expect(
    dialog.getByText("You can assign a maximum of 5 permissions per user.", { exact: true }),
  ).toBeVisible();
  await page.keyboard.press("Escape");
  await expect(dialog).toBeHidden({ timeout: 10_000 });
}
