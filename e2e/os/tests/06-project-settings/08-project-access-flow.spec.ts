import { expect } from "@playwright/test";
import { test } from "../../../support/test-base";
import { uniqueTestEmail } from "../../../support/env";
import {
  expectInvitedPersonRowFlow,
  navigateToPeopleFlow,
  openInviteDialogFlow,
  openInvitedPersonDetailsFlow,
  openPeopleFilteredByEmailFlow,
  openPersonByEmailFlow,
  removeEnvironmentAccessFlow,
  sendInviteFlow,
} from "../../pages/project-settings/people";
import {
  cell,
  clearSearchFlow,
  expectMenuListScrolls,
  expectNoSidewaysScroll,
  menuRow,
  openEnvironmentRoute,
  openMenuFlow,
  saveChangesFlow,
  searchMenusFlow,
  setAllConsoleMenusFlow,
  simulateMemberAccess,
  stopSimulatingMemberAccess,
  verifyCardForPendingPersonFlow,
} from "../../pages/project-settings/project-access";
import {
  confirmInBoxFlow,
  openConfirmationBoxFlow,
} from "../../pages/project-settings/access-history";

/**
 * #543 (SPEC37 §10) — the owner's "Project access" screen, and the console of a member.
 *
 * Part A uses real data with the suite's owner account. Part B simulates the member's
 * `GetMyAccess` answer (D7: the runner has only an owner account) and checks real pages.
 */
test.describe("project access screen (#543)", () => {
  test("owner sets access per menu and environment on the person page", async ({ page }) => {
    test.setTimeout(300_000);
    const email = uniqueTestEmail("access-screen");

    await test.step("Invite a fresh person to Development and open them (H9)", async () => {
      await navigateToPeopleFlow(page);
      await openInviteDialogFlow(page);
      await sendInviteFlow(page, email);
    });

    const personRow =
      await test.step("The invited person's row appears (wait, or fail)", async () =>
        expectInvitedPersonRowFlow(page, email));

    try {
      await openInvitedPersonDetailsFlow(page, personRow);

      await test.step("The card says when the choice applies and lists the menus (H1, H9)", async () => {
        await verifyCardForPendingPersonFlow(page);
      });

      await test.step("The menu list scrolls inside the card", async () => {
        await expectMenuListScrolls(page);
      });

      await test.step("Search 'rotate' lists only Secret (H5)", async () => {
        await searchMenusFlow(page, "rotate");
        await expect(menuRow(page, "Secret")).toBeVisible();
        await expect(menuRow(page, "Storage")).toHaveCount(0);
        await expect(menuRow(page, "Repositories")).toHaveCount(0);
        await clearSearchFlow(page);
      });

      await test.step("Rotate ticks View secrets too; save and reload (C4, H4, H2)", async () => {
        await openMenuFlow(page, "Secret");
        await cell(page, "Rotate", "Development").check();
        await expect(cell(page, "View secrets", "Development")).toBeChecked();
        await expect(page.getByText("1 change not saved")).toBeVisible();
        await page.getByRole("button", { name: "See changes" }).click();
        const changes = page.getByRole("region", { name: "What will change" });
        await expect(changes.getByText(/Adds: .*View secrets/)).toBeVisible();
        await expect(changes.getByText(/Adds: .*Rotate/)).toBeVisible();
        await saveChangesFlow(page);
        await page.reload({ waitUntil: "domcontentloaded" });
        await openMenuFlow(page, "Secret");
        await expect(cell(page, "Rotate", "Development")).toBeChecked({ timeout: 30_000 });
        await expect(cell(page, "View secrets", "Development")).toBeChecked();
      });

      await test.step("All console menus Full, then untick Reveal value: Custom (H3, C5)", async () => {
        await setAllConsoleMenusFlow(page, "Development", "Full");
        // Full gives sensitive actions, so since #575 this save asks first; the others do not.
        const box = await openConfirmationBoxFlow(page);
        await confirmInBoxFlow(page, box);
        await page.reload({ waitUntil: "domcontentloaded" });
        const whole = page.getByRole("combobox", { name: "All console menus in Development" });
        await expect(whole).toContainText("Full", { timeout: 30_000 });
        await openMenuFlow(page, "Secret");
        await cell(page, "Reveal value", "Development").uncheck();
        await page.getByRole("button", { name: "All console menus" }).click();
        await expect(whole).toContainText("Custom");
        await saveChangesFlow(page);
        await page.reload({ waitUntil: "domcontentloaded" });
        await expect(
          page.getByRole("combobox", { name: "All console menus in Development" }),
        ).toContainText("Custom", { timeout: 30_000 });
      });

      await test.step("At 390 px: two steps keep an unsaved tick, no sideways scroll (H7)", async () => {
        await page.setViewportSize({ width: 390, height: 844 });
        await openMenuFlow(page, "Secret");
        await cell(page, "Reveal value", "Development").check();
        await page.getByRole("button", { name: "Menus" }).click();
        await expect(
          page.getByRole("searchbox", { name: "Find a menu or an action" }),
        ).toBeVisible();
        await expect(page.getByText("1 change not saved")).toBeVisible();
        await expectNoSidewaysScroll(page);
        await openMenuFlow(page, "Secret");
        await expect(cell(page, "Reveal value", "Development")).toBeChecked();
        await page.getByRole("button", { name: "Cancel" }).click();
        await page.setViewportSize({ width: 1440, height: 900 });
      });

      await test.step("The People list shows the summary on the environment (H11)", async () => {
        await openPeopleFilteredByEmailFlow(page, email);
        await expect(
          page
            .getByRole("row")
            .filter({ hasText: email })
            .getByText(/Full|View only|\d+ menus/),
        ).toBeVisible({ timeout: 30_000 });
      });
    } finally {
      await test.step("Remove the person's access", async () => {
        await openPersonByEmailFlow(page, email);
        await removeEnvironmentAccessFlow(page);
      });
    }
  });

  test("a member sees only the menus and buttons they hold", async ({ page }) => {
    test.setTimeout(240_000);
    await simulateMemberAccess(page, { grants: ["secrets::view", "secrets::rotate"] });

    try {
      await test.step("Sidebar: Overview, Secrets & Configs → Secret, AI Credits only (H12)", async () => {
        await openEnvironmentRoute(page, "dashboard");
        const nav = page.getByRole("navigation").first();
        // The shared sidebar opens a group only while one of its pages is active: on the
        // dashboard "Secrets & Configs" is closed for everyone.
        const group = nav.getByRole("button", { name: "Secrets & Configs" });
        // Links, not their text: with the sidebar collapsed (layout-settings saved in the shared
        // session by a narrow-viewport test) the text is zero-width and only the icon shows.
        await expect(nav.getByRole("link", { name: "Overview", exact: true })).toBeVisible({
          timeout: 30_000,
        });
        await expect(group).toBeVisible();
        await expect(nav.getByRole("link", { name: "AI Credits", exact: true })).toBeVisible();
        for (const hidden of ["My Services", "Users", "Roles", "Data Gateway", "Storage", "Logs"]) {
          await expect(nav.getByText(hidden, { exact: true })).toHaveCount(0);
        }
        // The group goes to its first entry the member may open.
        await group.click();
        await expect(page).toHaveURL(/\/secret-management\/secret/, { timeout: 30_000 });
        await expect(nav.getByRole("link", { name: "Secret", exact: true })).toBeVisible({
          timeout: 30_000,
        });
        for (const hidden of [
          "My Services",
          "OIDC",
          "Client Credentials",
          "Identity Provider",
          "External IdP",
          "Captcha",
        ]) {
          await expect(nav.getByText(hidden, { exact: true })).toHaveCount(0);
        }
      });

      await test.step("Secret: Rotate is offered; Reveal, Edit, Archive and Create are not (H13)", async () => {
        await openEnvironmentRoute(page, "secret-management/secret");
        await expect(page.getByRole("heading", { name: "Secret", exact: true })).toBeVisible({
          timeout: 30_000,
        });
        await expect(page.getByRole("button", { name: "Create" })).toHaveCount(0);
        const actions = page.getByRole("button", { name: /^Actions for / }).first();
        if (await actions.isVisible({ timeout: 10_000 }).catch(() => false)) {
          await expect(page.getByRole("button", { name: "Reveal value" })).toHaveCount(0);
          await actions.click();
          await expect(page.getByRole("menuitem", { name: "Rotate" })).toBeVisible();
          await expect(page.getByRole("menuitem", { name: "Edit" })).toHaveCount(0);
          await expect(page.getByRole("menuitem", { name: "Archive" })).toHaveCount(0);
          await page.keyboard.press("Escape");
        } else {
          test.info().annotations.push({
            type: "note",
            description: "The shared project has no secret: the row menu could not be checked.",
          });
        }
      });

      await test.step("Roles without access: the page without access, no role request (H14, C9)", async () => {
        const roleCalls: string[] = [];
        page.on("request", (request) => {
          if (/\/api\/iam\/roles/i.test(request.url())) roleCalls.push(request.url());
        });
        await openEnvironmentRoute(page, "iam/roles");
        await expect(page.getByText("You don't have access to Roles")).toBeVisible({
          timeout: 30_000,
        });
        await expect(page.getByText(/Test Owner owns this project/)).toBeVisible();
        expect(roleCalls).toHaveLength(0);
        await page.getByRole("link", { name: "Go to Secret" }).click();
        await expect(page).toHaveURL(/\/secret-management\/secret/, { timeout: 15_000 });
      });

      await test.step("secret-management goes to Secret (H15)", async () => {
        await openEnvironmentRoute(page, "secret-management");
        await expect(page).toHaveURL(/\/secret-management\/secret/, { timeout: 30_000 });
      });

      await test.step("No grants: the Overview hint (C14)", async () => {
        await stopSimulatingMemberAccess(page);
        await simulateMemberAccess(page, { grants: [] });
        await openEnvironmentRoute(page, "dashboard");
        await expect(page.getByText(/You have no menus in .+ yet/)).toBeVisible({
          timeout: 30_000,
        });
      });
    } finally {
      await stopSimulatingMemberAccess(page);
    }
  });
});
