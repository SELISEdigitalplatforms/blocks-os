import { expect, test } from "../../../support/test-base";
import { uniqueTestEmail } from "../../../support/env";
import { archiveRoleFlow, navigateToRolesFlow } from "../../pages/identity-and-access/roles";
import {
  assertAccessTabLandingFlow,
  navigateToUsersFlow,
  openInviteUserDialogFlow,
  openInvitedUserDetailsFlow,
  sendInviteFlow,
} from "../../pages/identity-and-access/users";
import {
  addRolesAndExpectSuccessFlow,
  capRoles,
  checkAllRunRolesFlow,
  closeManageRolesFlow,
  createRunRolesFlow,
  expectSelectedCountFlow,
  openManageRolesAndReadCountFlow,
  searchRunRolesFlow,
  uncheckRoleAndSaveFlow,
  verifyAccessRolesPagedFlow,
  verifyPermissionCapKeptFlow,
  verifyRunRolesCheckedFlow,
} from "../../pages/identity-and-access/user-role-cap-56";

// #57 (spec §10): a user can hold more than five roles. Seven fresh roles are assigned to a
// freshly invited user through the real Manage roles picker, saved, reloaded and trimmed to six.
test.describe("flows", () => {
  test("#57 H1 H2 H3 H4 H5 H6 H9 H10 C6: assign seven roles to one user, save, reload, remove one", async ({
    page,
  }) => {
    test.setTimeout(480_000);

    const rid = Date.now();
    const prefix = `E2E56 ${rid}`;
    const roles = capRoles(rid);
    const names = roles.map((r) => r.name);
    const inviteEmail = uniqueTestEmail("role-cap-56");
    const created: string[] = [];

    try {
      await test.step("§10 step 1: create seven roles in Default", async () => {
        await navigateToRolesFlow(page);
        await createRunRolesFlow(page, roles, (name) => created.push(name));
      });

      await test.step("§10 step 2: invite a user into Default and open the Access tab", async () => {
        await navigateToUsersFlow(page);
        await openInviteUserDialogFlow(page);
        await sendInviteFlow(page, inviteEmail);
        await openInvitedUserDetailsFlow(page, inviteEmail);
        await assertAccessTabLandingFlow(page);
      });

      let k = 0;
      await test.step("§10 step 3: open Manage Roles, read the count, search the run's roles", async () => {
        k = await openManageRolesAndReadCountFlow(page);
        expect(Number.isInteger(k), "initial badge count").toBe(true);
        await searchRunRolesFlow(page, prefix, names.length);
      });

      await test.step("§10 step 4 (H1 H5 H2 H3 H9): all seven checkboxes stay enabled; the badge has no maximum", async () => {
        await checkAllRunRolesFlow(page, names, k);
      });

      await test.step("§10 step 5 (H4): Add saves the seven roles", async () => {
        await addRolesAndExpectSuccessFlow(page);
      });

      await test.step("§10 step 6 (H10): after a reload the Access tab pages the roles", async () => {
        await verifyAccessRolesPagedFlow(page, k + 7);
      });

      await test.step("§10 step 7: the reopened picker shows all seven roles checked", async () => {
        const reopened = await openManageRolesAndReadCountFlow(page);
        expect(reopened).toBe(k + 7);
        await searchRunRolesFlow(page, prefix, names.length);
        await verifyRunRolesCheckedFlow(page, names);
      });

      await test.step("§10 step 8 (H6): removing R7 saves, and the badge counts six more than before", async () => {
        await uncheckRoleAndSaveFlow(page, names[6]);
        await openManageRolesAndReadCountFlow(page);
        await expectSelectedCountFlow(page, k + 6);
        await closeManageRolesFlow(page);
      });

      await test.step("§10 step 9 (C6): permissions keep their cap of five", async () => {
        await verifyPermissionCapKeptFlow(page);
      });
    } finally {
      // §10 step 10: archive the run's roles (the flow confirms removing them from the user).
      // The invited user stays, as in the users flow: every run invites a unique address.
      await test.step("§10 step 10: archive the run's roles", async () => {
        for (const name of created) {
          await archiveRoleFlow(page, name);
        }
      });
    }
  });
});
