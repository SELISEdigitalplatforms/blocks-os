import { expect, type Response } from "@playwright/test";
import { test } from "../../../support/test-base";
import { applyTheme } from "../../pages/identity-and-access/user-status";
import { expectReadable } from "../../pages/shared/readability";
import {
  configMenuButton,
  deleteEmailConfigFlow,
  editEmailConfigAndSaveFlow,
  expandConfigRowAndVerifyFlow,
  fillAndSaveEmailConfigFlow,
  navigateToEmailFlow,
  openAddEmailConfigDialogFlow,
  openEditEmailAndCloseFlow,
  verifyDefaultConfigLockedFlow,
  verifyEmptyEmailStateFlow,
  verifyInboundProviderAndFieldsFlow,
  verifyOutboundProvidersOfferedFlow,
  verifySaveDisabledFlow,
  verifyConfigMenuFlow,
  verifyConfigUsageFlow,
  verifyOrganizationUiFlow,
} from "../../pages/secrets-and-configs/email";
import {
  editOffice365KeepingSecretFlow,
  editOffice365RotatingSecretFlow,
  expandOffice365RowAndVerifyFlow,
  fillAndSaveOffice365ConfigFlow,
  selectOffice365AndVerifyFormFlow,
  verifyOffice365BlankSecretRejectedFlow,
  verifyOffice365OfferedForBothDirectionsFlow,
} from "../../pages/secrets-and-configs/office365-email";

test.describe("flows", () => {
  test("Email flow: strict validation -> create -> expand details -> edit -> delete", async ({
    page,
  }) => {
    test.setTimeout(180_000);

    await test.step("Navigate to Email", async () => {
      await navigateToEmailFlow(page);
    });

    await test.step("The organization UI follows the project's multi-org setting (blocks-os#732 H7/H12)", async () => {
      await verifyOrganizationUiFlow(page);
    });

    await test.step("Empty state shows if no configuration exists yet", async () => {
      await verifyEmptyEmailStateFlow(page);
    });

    await test.step("The seeded Default configuration offers Assign templates and Edit in its ⋮ menu (blocks-os#732 H10, #734 H6)", async () => {
      await verifyDefaultConfigLockedFlow(page);
    });

    await test.step("Open the Add Configuration dialog", async () => {
      await openAddEmailConfigDialogFlow(page);
    });

    await test.step("Dark theme: the red star next to Name is readable (os#614 H1)", async () => {
      const star = page
        .getByRole("dialog")
        .locator("label")
        .filter({ hasText: /^Name\s*\*$/ })
        .getByText("*", { exact: true });
      try {
        await applyTheme(page, "dark");
        await expectReadable(star, "required star next to Name, dark theme");
      } finally {
        await applyTheme(page, "light");
      }
    });

    await test.step("'Save' stays disabled until required fields are valid", async () => {
      await verifySaveDisabledFlow(page);
    });

    await test.step("Provider offers Amazon SES and Zoho for Outbound", async () => {
      await verifyOutboundProvidersOfferedFlow(page);
    });

    await test.step("Switching Type to Inbound restricts Provider to Zoho and hides sender fields", async () => {
      await verifyInboundProviderAndFieldsFlow(page);
    });

    const configName = `Flow Email Config ${Date.now()}`;

    await test.step("Fill a valid outbound SMTP configuration, then save", async () => {
      await fillAndSaveEmailConfigFlow(page, configName);
    });

    await test.step("Find the new configuration and expand its accordion row", async () => {
      await expandConfigRowAndVerifyFlow(page, configName);
    });

    await test.step("Its ⋮ menu offers Assign templates, Edit and Delete (blocks-os#732 H10, #734 H6)", async () => {
      await verifyConfigMenuFlow(page, configName);
    });

    await test.step("Dark theme: Delete in its ⋮ menu is readable, also highlighted (os#614 H1)", async () => {
      const deleteItem = page.getByRole("menuitem", { name: "Delete", exact: true });
      try {
        await applyTheme(page, "dark");
        await configMenuButton(page, configName).click();
        await expectReadable(deleteItem, "Delete menu item, dark theme");
        // Delete is the last item: End moves the keyboard highlight onto it.
        await page.keyboard.press("End");
        await expect(deleteItem).toHaveAttribute("data-highlighted", "");
        await expectReadable(deleteItem, "highlighted Delete menu item, dark theme");
        await page.keyboard.press("Escape");
        await expect(page.getByRole("menuitem")).toHaveCount(0);
      } finally {
        await applyTheme(page, "light");
      }
    });

    await test.step("The expanded card says no template uses it yet (blocks-os#732 H11)", async () => {
      await verifyConfigUsageFlow(page, configName, 0);
    });

    await test.step("Reopen the configuration for editing and close without changes", async () => {
      await openEditEmailAndCloseFlow(page, configName);
    });

    await test.step("Edit the configuration (Organization absent, or read-only with multi-org) and save", async () => {
      await editEmailConfigAndSaveFlow(page, configName, "Flow Sender Updated");
    });

    await test.step("Delete it from the ⋮ menu; the dialog shows its usage (blocks-os#732 C9)", async () => {
      await deleteEmailConfigFlow(page, configName);
    });
  });

  test("Office 365 flow: outbound OAuth -> create -> details -> keep secret -> rotate -> delete", async ({
    page,
  }) => {
    test.setTimeout(180_000);

    // No Microsoft tenant and no live SMTP connection are needed: this covers
    // configuration only. Delivery belongs to the blocks-logic dependency.
    const configName = `Flow O365 Config ${Date.now()}`;
    const clientSecret = `o365-disposable-${Date.now()}`;
    const replacementSecret = `o365-rotated-${Date.now()}`;

    await test.step("Navigate to Email", async () => {
      await navigateToEmailFlow(page);
    });

    await test.step("Open the Add Configuration dialog", async () => {
      await openAddEmailConfigDialogFlow(page);
    });

    await test.step("Provider offers Office 365 for Outbound and Inbound", async () => {
      await verifyOffice365OfferedForBothDirectionsFlow(page);
    });

    await test.step("Selecting it locks the transport, hides the password controls and shows the OAuth fields", async () => {
      await selectOffice365AndVerifyFormFlow(page);
    });

    let listRefresh: Promise<Response> | undefined;
    await test.step("Save a valid configuration and check the response carries no secret material", async () => {
      ({ listRefresh } = await fillAndSaveOffice365ConfigFlow(page, configName, clientSecret));
    });

    await test.step("Expand the new row and verify the label, transport and 'Configured' secret", async () => {
      await expandOffice365RowAndVerifyFlow(page, configName, clientSecret, listRefresh);
    });

    await test.step("A whitespace-only replacement secret is rejected rather than preserved", async () => {
      await verifyOffice365BlankSecretRejectedFlow(page, configName);
    });

    await test.step("Editing with a blank secret keeps the one on file", async () => {
      await editOffice365KeepingSecretFlow(page, configName, "Contoso Alerts");
    });

    await test.step("Editing with a replacement secret rotates it, leaking nothing", async () => {
      await editOffice365RotatingSecretFlow(page, configName, replacementSecret);
    });

    await test.step("Delete the configuration via its confirmation dialog", async () => {
      await deleteEmailConfigFlow(page, configName);
    });
  });
});
