import type { Request } from "@playwright/test";
import { expect, test } from "../../../support/test-base";
import {
  addAndRemoveRedirectUriRowFlow,
  addDomainChipFlow,
  cancelIdentityProviderDialogFlow,
  changeProviderPickFlow,
  closeDialogFlow,
  createByosProviderFlow,
  deleteIdentityProviderFlow,
  deleteMicrosoftEntryIfPresentFlow,
  domainChips,
  domainsInput,
  disableAndReenableProviderFlow,
  entryDomainsDetail,
  expandProviderRowKvFlow,
  microsoftEntryRow,
  navigateToIdentityProvidersFlow,
  nextIdentityProviderWrite,
  openAddIdentityProviderDialogFlow,
  openEditIdentityProviderFlow,
  openEnterpriseGalleryCardFlow,
  openGoogleGalleryCardFlow,
  openMicrosoftAddDialogFlow,
  pickManualBlocksOidcHelpFlow,
  reloadAndExpandMicrosoftEntryFlow,
  reloadAndFindProviderRowFlow,
  snapAtBothWidths,
  verifyAddProviderDisabledFlow,
  verifyBlocksOidcWellKnownUrlFlow,
  verifyByosHasNoDomainsFlow,
  verifyEmptyStateFlow,
  verifySocialProvidersOfferedFlow,
} from "../../pages/secrets-and-configs/identity-providers";

test.describe("flows", () => {
  test("Identity Provider flow: create -> new provider appears in the list", async ({ page }) => {
    test.setTimeout(180_000);

    await test.step("Navigate to Identity Provider", async () => {
      await navigateToIdentityProvidersFlow(page);
    });

    await test.step("A fresh project starts with the empty-state gallery", async () => {
      await verifyEmptyStateFlow(page);
    });

    await test.step("Clicking the Google gallery card opens the dialog with a pre-fill banner and help", async () => {
      await openGoogleGalleryCardFlow(page, { cancel: false });
    });

    await test.step("Change clears the banner/help and resets to the blank dialog state", async () => {
      await changeProviderPickFlow(page);
    });

    await test.step("Manually picking Blocks OIDC shows its help box without a banner", async () => {
      await pickManualBlocksOidcHelpFlow(page);
    });

    await test.step("Close this dialog", async () => {
      await closeDialogFlow(page);
    });

    await test.step("Clicking the Blocks OIDC gallery card opens a blank add dialog preset to it, with its own banner/help", async () => {
      await openEnterpriseGalleryCardFlow(page, "Blocks OIDC");
    });

    await test.step("Reopening the Blocks OIDC gallery card shows the banner again (not permanently dismissed)", async () => {
      await openEnterpriseGalleryCardFlow(page, "Blocks OIDC");
    });

    await test.step("Open the Add Identity Provider dialog", async () => {
      await openAddIdentityProviderDialogFlow(page);
    });

    await test.step("'Add Provider' stays disabled until the form is valid", async () => {
      await verifyAddProviderDisabledFlow(page);
    });

    await test.step("Social provider type shows a provider Select (Google/Microsoft)", async () => {
      await verifySocialProvidersOfferedFlow(page);
    });

    await test.step("Blocks OIDC type shows an auto-generated, read-only Well Known URL", async () => {
      await verifyBlocksOidcWellKnownUrlFlow(page);
    });

    await test.step("Redirect URI: add and remove extra rows", async () => {
      await addAndRemoveRedirectUriRowFlow(page);
    });

    await test.step("Cancel discards entered data", async () => {
      await cancelIdentityProviderDialogFlow(page);
    });

    const providerName = `flow-idp-${Date.now()}`;

    await test.step("Switch to BYOS, fill the form, and save", async () => {
      await createByosProviderFlow(
        page,
        providerName,
        `flow-client-id-${Date.now()}`,
        "flow-client-secret-value",
        "https://example.com/callback",
      );
    });

    let providerRow: ReturnType<typeof page.getByRole>;
    await test.step("Reload and find the new provider row", async () => {
      providerRow = await reloadAndFindProviderRowFlow(page, providerName);
    });

    await test.step("Expand the row to see its KV details", async () => {
      await expandProviderRowKvFlow(page, providerRow);
    });

    await test.step("Edit the provider: Provider Type/Name/Client ID are locked, Secret is blank", async () => {
      await openEditIdentityProviderFlow(page, providerRow);
    });

    await test.step("Disable then re-enable the provider via its status action", async () => {
      await disableAndReenableProviderFlow(page, providerRow);
    });

    await test.step("Delete the provider via its confirmation dialog", async () => {
      await deleteIdentityProviderFlow(page, providerRow);
    });
  });

  // #414 §10 Part A (story #409 rules 3-4): email domains on a social entry, through IAM and back.
  test("Identity Provider domains: normalise, refuse, save, show, edit (#414)", async ({
    page,
  }, testInfo) => {
    test.setTimeout(240_000);
    const ts = Date.now();
    const displayName = `E2E Domains ${ts}`;
    const dialog = page.getByRole("dialog");

    try {
      await test.step("1. Add Microsoft with Display Name, Client ID, Client Secret and the IAM login redirect URI", async () => {
        await navigateToIdentityProvidersFlow(page);
        await openMicrosoftAddDialogFlow(page, {
          displayName,
          clientId: `e2e-409-${ts}`,
          clientSecret: "e2e-dummy-secret",
        });
      });

      await test.step("2. Domains are normalised; invalid and duplicate ones are refused (H2, C1, C2)", async () => {
        await addDomainChipFlow(page, "  E2E-409.Example.COM. ");
        await addDomainChipFlow(page, "müller.de");
        expect(await domainChips(page)).toEqual(["e2e-409.example.com", "xn--mller-kva.de"]);

        await domainsInput(page).fill("@x.com");
        await expect(
          dialog.getByText(
            "Enter a domain such as example.com, without @, http://, a path, a port or *.",
          ),
        ).toBeVisible();
        await domainsInput(page).press("Enter");
        expect(await domainChips(page)).toHaveLength(2);
        await domainsInput(page).fill("");

        await domainsInput(page).fill("E2E-409.example.com");
        await expect(dialog.getByText("e2e-409.example.com is already in the list.")).toBeVisible();
        await domainsInput(page).fill("");
      });

      await test.step("3. Add Provider sends both domains (H3)", async () => {
        const create = nextIdentityProviderWrite(page, "POST");
        await dialog.getByRole("button", { name: "Add Provider", exact: true }).click();
        expect((await create).domains).toEqual(["e2e-409.example.com", "xn--mller-kva.de"]);
        await expect(page.getByText("Identity provider created successfully").first()).toBeVisible({
          timeout: 15_000,
        });
      });

      await test.step("4. After a reload the expanded row shows the domains (H6)", async () => {
        const row = await reloadAndExpandMicrosoftEntryFlow(page, displayName);
        await expect(entryDomainsDetail(row)).toContainText(
          "e2e-409.example.com, xn--mller-kva.de",
        );
      });

      await test.step("5. Edit: chips in order; pending text blocks the save; removing one saves the rest (H4, H5, C7)", async () => {
        const row = microsoftEntryRow(page, displayName);
        await row.getByRole("button", { name: "Edit provider" }).click();
        await expect(page.getByRole("heading", { name: "Edit Identity Provider" })).toBeVisible({
          timeout: 10_000,
        });
        // The title shows at once; the form (and its chips) follows once the provider is read
        // from IAM (`GET …/identity-providers/{id}`), so wait for that before reading the chips.
        await expect(page.getByRole("dialog").getByLabel("Loading provider")).toHaveCount(0, {
          timeout: 10_000,
        });
        await expect(domainsInput(page)).toBeVisible();
        expect(await domainChips(page)).toEqual(["e2e-409.example.com", "xn--mller-kva.de"]);

        await domainsInput(page).fill("x.com");
        let putSent = false;
        const onRequest = (request: Request) => {
          if (request.method() === "PUT" && /\/auth\/identity-providers\//.test(request.url())) {
            putSent = true;
          }
        };
        page.on("request", onRequest);
        await dialog.getByRole("button", { name: "Save Changes", exact: true }).click();
        await expect(
          dialog.getByText("Press Enter to add x.com, or clear the field."),
        ).toBeVisible();
        await page.waitForTimeout(2_000);
        page.off("request", onRequest);
        expect(putSent, "no PUT while text is pending").toBe(false);

        await snapAtBothWidths(page, testInfo, "a-identity-provider-domains");

        await domainsInput(page).fill("");
        await dialog.getByRole("button", { name: "Remove xn--mller-kva.de" }).click();
        const update = nextIdentityProviderWrite(page, "PUT");
        await dialog.getByRole("button", { name: "Save Changes", exact: true }).click();
        expect((await update).domains).toEqual(["e2e-409.example.com"]);
        await expect(page.getByText("Identity provider updated successfully").first()).toBeVisible({
          timeout: 15_000,
        });

        const reloaded = await reloadAndExpandMicrosoftEntryFlow(page, displayName);
        await expect(entryDomainsDetail(reloaded)).toContainText("e2e-409.example.com");
        await expect(entryDomainsDetail(reloaded)).not.toContainText("xn--mller-kva.de");
      });

      await test.step("6. BYOS has no Domains field (C4)", async () => {
        await verifyByosHasNoDomainsFlow(page);
      });
    } finally {
      await deleteMicrosoftEntryIfPresentFlow(page, displayName);
    }
  });
});
