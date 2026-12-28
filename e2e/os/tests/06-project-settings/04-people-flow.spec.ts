import { test } from "../../../support/test-base";
import { uniqueTestEmail } from "../../../support/env";
import {
  exercisePaginationFlow,
  expectInvitedPersonRowFlow,
  navigateToPeopleFlow,
  openInviteDialogFlow,
  openInvitedPersonDetailsFlow,
  openPersonByEmailFlow,
  removeEnvironmentAccessFlow,
  resendInvitationFlow,
  returnToPeopleListFlow,
  searchPeopleByEmailFlow,
  sendInviteFlow,
  verifyAlreadyInvitedValidationFlow,
  verifyDuplicateRecipientRowFlow,
  verifyEnvironmentAccessHeadingFlow,
  verifyInvalidEmailValidationFlow,
  verifyMobileEnvironmentAccessLayoutFlow,
  verifyOwnerVisibleFlow,
  verifyPendingInviteBadgeFlow,
  verifyRecipientsRequiredFlow,
} from "../../pages/project-settings/people";

test.describe("flows", () => {
  // A wrong locator fails after 30 s, leaving time for the cleanup in the finally block.
  test.use({ actionTimeout: 30_000 });

  test("People flow: strict validation -> send invite (active or inactive)", async ({ page }) => {
    test.setTimeout(240_000);

    await test.step("Open People", async () => {
      await navigateToPeopleFlow(page);
    });

    await test.step("The project owner appears in the list", async () => {
      await verifyOwnerVisibleFlow(page);
    });

    await test.step("Pagination controls on the People table", async () => {
      await exercisePaginationFlow(page);
    });

    await test.step("Open the Invite dialog", async () => {
      await openInviteDialogFlow(page);
    });

    await test.step("Strict validation: recipients and environments are required", async () => {
      await verifyRecipientsRequiredFlow(page);
      await verifyInvalidEmailValidationFlow(page);
    });

    await test.step("Multi-recipient: add a row, duplicate email in form is rejected, then remove it", async () => {
      await verifyDuplicateRecipientRowFlow(page);
    });

    const inviteEmail = uniqueTestEmail("flow-people");

    await test.step("Send invite for a fresh email (active or inactive is fine)", async () => {
      await sendInviteFlow(page, inviteEmail);
    });

    // The row is written asynchronously after People/Invite: wait for it in the list filtered by
    // the address, or fail. Post-merge run r3 passed without the steps below ("row not yet in
    // list") and left its person in the project.
    const personRow =
      await test.step("The invited person's row appears (wait, or fail)", async () =>
        expectInvitedPersonRowFlow(page, inviteEmail));

    let removed = false;
    try {
      await test.step("The invited person shows a Pending Invite badge", async () => {
        await verifyPendingInviteBadgeFlow(page, personRow);
      });

      await test.step("Search filters the list by email", async () => {
        await searchPeopleByEmailFlow(page, personRow, inviteEmail);
      });

      await test.step("Re-inviting the same email is rejected as already invited", async () => {
        await verifyAlreadyInvitedValidationFlow(page, inviteEmail);
      });

      // The search step ends on the whole list (10 rows a page, sorted by email): filter it again
      // and wait for the row. The invitation is still pending, so "Resend Invitation" must be there.
      await test.step("Resend Invitation to the still-pending person", async () => {
        await expectInvitedPersonRowFlow(page, inviteEmail);
        await resendInvitationFlow(page, personRow);
      });

      await test.step("Open the invited person's details page", async () => {
        await openInvitedPersonDetailsFlow(page, personRow);
      });

      await test.step("Details and Environment Access render on one page (no tabs)", async () => {
        await verifyEnvironmentAccessHeadingFlow(page);
      });

      await test.step("Mobile: the single-page layout still renders Environment Access", async () => {
        await verifyMobileEnvironmentAccessLayoutFlow(page);
      });

      // The person has one environment: after its removal People/Gets has no row for them, so the
      // page shows "user data not available" instead of the Environment Access card. There is then
      // nothing to grant back from, and inviting the address again would leave a person behind.
      await test.step("Remove environment access", async () => {
        await removeEnvironmentAccessFlow(page);
        removed = true;
      });
    } finally {
      if (!removed) {
        await test.step("Cleanup: remove the person's access after a failed step", async () => {
          await openPersonByEmailFlow(page, inviteEmail);
          await removeEnvironmentAccessFlow(page);
        });
      }
    }

    await test.step("Return to the People list", async () => {
      await returnToPeopleListFlow(page);
    });
  });
});
