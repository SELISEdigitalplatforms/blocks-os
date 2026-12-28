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
  expectNoSidewaysScroll,
  openEnvironmentRoute,
  openMenuFlow,
  saveChangesFlow,
  setAllConsoleMenusFlow,
  simulateMemberAccess,
  stopSimulatingMemberAccess,
} from "../../pages/project-settings/project-access";
import {
  cancelConfirmationBoxFlow,
  capturePeopleSession,
  confirmInBoxFlow,
  historyRequest,
  newestEntryOf,
  openAccessHistoryTabFlow,
  openConfirmationBoxFlow,
  openPersonHistoryFromRowMenuFlow,
  pickFilterFlow,
  resetHistoryFiltersFlow,
  searchHistoryFlow,
  showEveryoneFlow,
} from "../../pages/project-settings/access-history";

/**
 * #575 (SPEC38 §10) — the project's access history, the confirmation before sensitive access and
 * the separate sensitive actions of a member's console.
 *
 * Runs on dev after the merge and after the list documents of §6.6 were changed there. Part A uses
 * real data with the suite's owner account on the project `test`: its entries stay in the history,
 * so every step looks for this test's own address. Part B simulates the member's `GetMyAccess`
 * answer (D11: the runner has only an owner account) and checks real pages.
 */
test.describe("project access history (#575)", () => {
  // A wrong locator fails after 30 s instead of waiting for the whole test limit.
  test.use({ actionTimeout: 30_000 });

  test("owner reads the history and confirms sensitive access", async ({ page }) => {
    test.setTimeout(420_000);
    const email = uniqueTestEmail("access-history");

    await test.step("1. Invite a fresh person to one environment", async () => {
      await navigateToPeopleFlow(page);
      await openInviteDialogFlow(page);
      await sendInviteFlow(page, email);
    });

    await test.step("The invited person's row appears (wait, or fail)", async () => {
      await expectInvitedPersonRowFlow(page, email);
    });

    try {
      await test.step("2. The newest entry of the address is Invited, with no menus (H1, H3)", async () => {
        await openAccessHistoryTabFlow(page);
        const entry = newestEntryOf(page, email);
        await expect(entry).toBeVisible({ timeout: 30_000 });
        await expect(entry.getByText("Invited", { exact: true })).toBeVisible();
        await expect(entry.getByText("Starts with no menus")).toBeVisible();
        await expect(
          entry
            .getByText("Development")
            .or(entry.getByText(/Staging|Production/))
            .first(),
        ).toBeVisible();
        await expect(entry.getByRole("cell").last()).not.toHaveText("");
        await expect(
          page.getByText("Changes made before the history was added are not listed."),
        ).toBeVisible();
      });

      await test.step("3. Rotate on Secret saves at once, without the box (H11)", async () => {
        await page.getByRole("tab", { name: "People" }).click();
        await openInvitedPersonDetailsFlow(page, page.getByRole("row").filter({ hasText: email }));
        await openMenuFlow(page, "Secret");
        await cell(page, "Rotate", "Development").check();
        await saveChangesFlow(page);
        await expect(page.getByRole("dialog")).toHaveCount(0);
      });

      await test.step("4. Read mailbox and Send to any address ask first; Cancel keeps both (H10, H12, C13)", async () => {
        await openMenuFlow(page, "Email Management");
        await expect(page.getByText("Opens sent and received emails").first()).toBeVisible();
        await expect(page.getByText("Can email people outside this project").first()).toBeVisible();
        await cell(page, "Read mailbox", "Development").check();
        await cell(page, "Send to any address", "Development").check();
        const box = await openConfirmationBoxFlow(page);
        await expect(box.getByText(/^Email Management in /)).toBeVisible();
        await expect(box.getByText("Read mailbox")).toBeVisible();
        await expect(box.getByText("Opens sent and received emails")).toBeVisible();
        await expect(box.getByText("Send to any address")).toBeVisible();
        await expect(box.getByText("Can email people outside this project")).toBeVisible();
        await expect(box.getByText(/as soon as they accept the invitation/)).toBeVisible();
        await cancelConfirmationBoxFlow(page, box);
        await expect(cell(page, "Read mailbox", "Development")).toBeChecked();
        await expect(cell(page, "Send to any address", "Development")).toBeChecked();
        const again = await openConfirmationBoxFlow(page);
        // C21: at 390 px the box fills the width, its buttons stay visible, nothing scrolls sideways.
        await page.setViewportSize({ width: 390, height: 844 });
        await expect(again.getByRole("button", { name: "Save changes" })).toBeInViewport();
        await expect(again.getByRole("button", { name: "Cancel" })).toBeInViewport();
        await expectNoSidewaysScroll(page);
        await page.setViewportSize({ width: 1440, height: 900 });
        await confirmInBoxFlow(page, again);
      });

      await test.step("5. Row menu: only this person; Access changed, Sensitive, three actions added (H2, H8, H9)", async () => {
        await openPeopleFilteredByEmailFlow(page, email);
        await openPersonHistoryFromRowMenuFlow(page, email);
        await expect(page.getByText(/^Person: /)).toBeVisible();
        await expect(page.getByPlaceholder("Minimum 3 characters…")).toHaveCount(0);
        const rows = page.getByRole("table").getByRole("row");
        await expect(
          rows.filter({ hasNotText: email }).filter({ has: page.getByRole("cell") }),
        ).toHaveCount(0);
        const entry = newestEntryOf(page, email);
        await expect(entry.getByText("Access changed", { exact: true })).toBeVisible();
        await expect(entry.getByText("Sensitive", { exact: true })).toBeVisible();
        // The person starts without View templates, so it is added with the two sensitive actions.
        await expect(entry.getByText("Email Management: 3 actions added")).toBeVisible();
        await entry.getByRole("button", { name: "Show details" }).click();
        const added = entry
          .getByRole("paragraph")
          .filter({ has: page.getByText("Added:", { exact: true }) });
        await expect(added).toHaveCount(1);
        for (const action of ["View templates", "Read mailbox", "Send to any address"]) {
          await expect(added).toContainText(action);
        }
        await showEveryoneFlow(page);
        await expect(page).not.toHaveURL(/[?&]person=/);
      });

      await test.step("6. Change = Invited; a short search changes nothing; the email finds the person; reload keeps it; Reset (H7, C8)", async () => {
        await pickFilterFlow(page, "Change", "Invited", (url) =>
          url.searchParams.getAll("changes").includes("Invited"),
        );
        await expect(page).toHaveURL(/historyChanges=Invited/);
        const kinds = page
          .getByRole("table")
          .getByRole("row")
          .filter({ has: page.getByRole("cell") });
        await expect(kinds.first()).toBeVisible({ timeout: 30_000 });
        // The rows of the previous answer stay until the new one is drawn: wait until none is left.
        await expect(kinds.filter({ hasNotText: /Invited|Added to an environment/ })).toHaveCount(
          0,
          { timeout: 15_000 },
        );
        const before = await kinds.count();
        await searchHistoryFlow(page, "Name", "ac");
        await expect(kinds).toHaveCount(before);
        await searchHistoryFlow(page, "Email", email);
        await expect(page).toHaveURL(/historySearch=/);
        await expect(kinds.filter({ hasNotText: email })).toHaveCount(0, { timeout: 15_000 });
        await expect(newestEntryOf(page, email)).toBeVisible();
        await page.reload({ waitUntil: "domcontentloaded" });
        await expect(page).toHaveURL(/historyChanges=Invited/);
        await expect(newestEntryOf(page, email)).toBeVisible({ timeout: 30_000 });
        await resetHistoryFiltersFlow(page);
      });

      await test.step("7. All console menus Full: the box shows the Full block only (H10)", async () => {
        await openPersonByEmailFlow(page, email);
        await setAllConsoleMenusFlow(page, "Development", "Full");
        const box = await openConfirmationBoxFlow(page);
        await expect(box.getByText(/, the whole environment$/)).toBeVisible();
        await expect(box.getByText("Full access, also to menus added later")).toBeVisible();
        await expect(box.getByText(/^Email Management in /)).toHaveCount(0);
        await confirmInBoxFlow(page, box);
        await navigateToPeopleFlow(page);
        await openAccessHistoryTabFlow(page);
        await expect(newestEntryOf(page, email).getByText("Full access given")).toBeVisible({
          timeout: 30_000,
        });
      });

      await test.step("9. At 390 px the tab shows every entry as a block, without sideways scrolling (C21)", async () => {
        await page.setViewportSize({ width: 390, height: 844 });
        await expect(page.getByRole("listitem").filter({ hasText: email }).first()).toBeVisible({
          timeout: 30_000,
        });
        await expectNoSidewaysScroll(page);
        await page.setViewportSize({ width: 1440, height: 900 });
      });

      await test.step("10. By request: no projectGroupId 400, unknown change 400, pageSize 500 at most 100 (C6, C7)", async () => {
        const { headers, groupId } = await capturePeopleSession(page);
        const missing = await historyRequest(page, headers, "");
        expect(missing.status).toBe(400);
        expect(JSON.stringify(missing.json)).toContain("property_missing");
        const unknown = await historyRequest(
          page,
          headers,
          `?projectGroupId=${encodeURIComponent(groupId)}&changes=Deleted`,
        );
        expect(unknown.status).toBe(400);
        expect(JSON.stringify(unknown.json)).toContain("invalid_filter");
        const big = await historyRequest(
          page,
          headers,
          `?projectGroupId=${encodeURIComponent(groupId)}&pageSize=500`,
        );
        expect(big.status).toBe(200);
        expect((big.json.changes as unknown[]).length).toBeLessThanOrEqual(100);
      });
    } finally {
      await test.step("8. Remove the person's access", async () => {
        await openPersonByEmailFlow(page, email);
        await removeEnvironmentAccessFlow(page);
      });
    }

    // After the cleanup, and only when the steps above passed (they gave Full access).
    await test.step("8. The history has the Removed entry: Removed from the project, Full access, no longer in the project (H5)", async () => {
      await navigateToPeopleFlow(page);
      await openAccessHistoryTabFlow(page);
      const entry = newestEntryOf(page, email);
      await expect(entry.getByText("Removed from the project")).toBeVisible({
        timeout: 30_000,
      });
      await expect(entry.getByText("No longer in the project")).toBeVisible();
      await entry.getByRole("button", { name: "Show details" }).click();
      await expect(entry.getByText("Full access", { exact: true })).toBeVisible();
    });
  });

  test("a member sees no history and only the sensitive actions they hold", async ({ page }) => {
    test.setTimeout(300_000);

    try {
      await test.step("11. Not the owner: no tabs, no row menu item, ?tab=history shows People, no History request (C1)", async () => {
        const historyCalls: string[] = [];
        page.on("request", (request) => {
          if (/\/ProjectAccess\/History/i.test(request.url())) historyCalls.push(request.url());
        });
        await simulateMemberAccess(page, { grants: [] });
        await navigateToPeopleFlow(page);
        await expect(page.getByRole("tab", { name: "Access history" })).toHaveCount(0);
        const menu = page.getByRole("button", { name: "Open menu" }).first();
        if (await menu.isVisible({ timeout: 5_000 }).catch(() => false)) {
          await menu.click();
          await expect(page.getByRole("menuitem", { name: "Access history" })).toHaveCount(0);
          await page.keyboard.press("Escape");
        }
        await page.goto(`${page.url().split("?")[0]}?tab=history`);
        await expect(page.getByRole("heading", { name: "People" }).first()).toBeVisible({
          timeout: 30_000,
        });
        await expect(page.getByRole("tab", { name: "Access history" })).toHaveCount(0);
        expect(historyCalls).toHaveLength(0);
        await stopSimulatingMemberAccess(page);
      });

      await test.step("12. Templates only without the mailbox; with mailbox and send-any all are there (C16, H13)", async () => {
        const mailboxCalls: string[] = [];
        page.on("request", (request) => {
          if (/GetMailBoxMail/i.test(request.url())) mailboxCalls.push(request.url());
        });
        await simulateMemberAccess(page, { grants: ["email-management::view"] });
        await openEnvironmentRoute(page, "email-management?emailTab=Inbox");
        await expect(page.getByText("Email Templates").first()).toBeVisible({
          timeout: 30_000,
        });
        await expect(page.getByRole("tab", { name: "Incoming Mails" })).toHaveCount(0);
        await expect(page.getByRole("tab", { name: "Outgoing Mails" })).toHaveCount(0);
        expect(mailboxCalls).toHaveLength(0);
        await openEnvironmentRoute(page, "email-management/usage/x");
        await expect(page.getByText("You don't have access to Mailbox")).toBeVisible({
          timeout: 30_000,
        });
        expect(mailboxCalls).toHaveLength(0);
        await stopSimulatingMemberAccess(page);

        await simulateMemberAccess(page, {
          grants: [
            "email-management::view",
            "email-management::mailbox",
            "email-management::send-any",
          ],
        });
        await openEnvironmentRoute(page, "email-management");
        await expect(page.getByRole("tab", { name: "Incoming Mails" })).toBeVisible({
          timeout: 30_000,
        });
        await expect(page.getByRole("tab", { name: "Outgoing Mails" })).toBeVisible();
        await stopSimulatingMemberAccess(page);
      });

      await test.step("13. users::view: rows stay on the list and a user's page has no access; users::details opens it (C15, H14)", async () => {
        const userCalls: string[] = [];
        page.on("request", (request) => {
          if (/\/api\/iam\/users\/x(\?|$)/i.test(request.url())) userCalls.push(request.url());
        });
        await simulateMemberAccess(page, { grants: ["users::view"] });
        await openEnvironmentRoute(page, "iam/users");
        const firstRow = page.getByRole("main").getByText(/@/).first();
        if (await firstRow.isVisible({ timeout: 30_000 }).catch(() => false)) {
          await firstRow.click();
          await expect(page).not.toHaveURL(/\/iam\/user-detail\//);
        }
        await openEnvironmentRoute(page, "iam/user-detail/x");
        await expect(page.getByText("You don't have access to User details")).toBeVisible({
          timeout: 30_000,
        });
        expect(userCalls).toHaveLength(0);
        await stopSimulatingMemberAccess(page);

        await simulateMemberAccess(page, { grants: ["users::view", "users::details"] });
        await openEnvironmentRoute(page, "iam/users");
        const row = page.getByRole("main").getByRole("button").filter({ hasText: /@/ }).first();
        if (await row.isVisible({ timeout: 30_000 }).catch(() => false)) {
          await row.click();
          await expect(page).toHaveURL(/\/iam\/user-detail\//, { timeout: 15_000 });
        } else {
          test.info().annotations.push({
            type: "note",
            description: "The environment has no user: opening a row could not be checked.",
          });
        }
      });
    } finally {
      await stopSimulatingMemberAccess(page);
    }
  });
});
