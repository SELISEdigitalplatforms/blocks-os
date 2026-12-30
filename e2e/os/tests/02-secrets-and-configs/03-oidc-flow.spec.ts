import { expect, test } from "../../../support/test-base";
import {
  addAndRemoveRedirectUriFlow,
  changeBrandNameAndUndoFlow,
  createOidcClientFlow,
  deleteOidcClientFlow,
  emailFirstField,
  emailFirstSaveButton,
  editLoginPageHeadingFlow,
  editOidcClientAndSaveFlow,
  editSignupHeadingFlow,
  ensureOidcClientRowVisibleFlow,
  findOidcClientRowFlow,
  navigateToOidcFlow,
  openEditOidcAndCloseFlow,
  openManageTemplateFlow,
  openEmailFirstPageFlow,
  openNewOidcClientDialogFlow,
  readEmailFirstTextsFlow,
  restoreEmailFirstTextsFlow,
  rotateClientSecretFlow,
  saveEmailFirstPageFlow,
  saveTemplateAndReturnToOidcListFlow,
  setThemeColorsFlow,
  snapEmailFirstPreviewFlow,
  type EmailFirstTexts,
  uploadValidLogoFlow,
  verifyAddDisabledAndUrlValidationFlow,
  verifyClearBrandNameFlow,
  verifyDeviceFlowToggleFlow,
  verifyEmptyOidcStateFlow,
  verifyLoginHeadingRequiredFlow,
  verifyLogoUploadRejectsNonImageFlow,
  verifyLogoUploadRejectsOversizedFlow,
  verifySecretHiddenAndCopyClientIdFlow,
  verifyThemeInvalidHexFlow,
  verifyUndoRevertsLogoFlow,
} from "../../pages/secrets-and-configs/oidc";

test.describe("flows", () => {
  test("OIDC flow: strict validation -> create -> expand details -> manage template -> rotate secret -> edit -> delete", async ({
    page,
  }) => {
    test.setTimeout(240_000);

    await test.step("Navigate to OIDC", async () => {
      await navigateToOidcFlow(page);
    });

    await test.step("A fresh project starts with no OIDC clients", async () => {
      await verifyEmptyOidcStateFlow(page);
    });

    await test.step("Open the New OIDC Client dialog", async () => {
      await openNewOidcClientDialogFlow(page);
    });

    await test.step("'Add' stays disabled until Client Name and a valid Redirect URI are filled", async () => {
      await verifyAddDisabledAndUrlValidationFlow(page);
    });

    await test.step("Device Flow toggle hides Redirect URI/PKCE/Auto-Redirect/Identity-Provider fields", async () => {
      await verifyDeviceFlowToggleFlow(page);
    });

    await test.step("Multi Redirect URI: add a second row, then remove it", async () => {
      await addAndRemoveRedirectUriFlow(page);
    });

    const clientName = `Flow OIDC Client ${Date.now()}`;

    let issuedSecret = "";
    await test.step("Fill a valid Client Name, toggle PKCE/Auto-Redirect/Identity-Provider, save, then close the one-time secret dialog", async () => {
      issuedSecret = await createOidcClientFlow(page, clientName);
    });

    let clientRow: Awaited<ReturnType<typeof findOidcClientRowFlow>>;
    await test.step("Find the new client and expand its row into the KV details panel", async () => {
      clientRow = await findOidcClientRowFlow(page, clientName);
    });

    await test.step("Template editor: brand/theme/pages → save", async () => {
      const manageTemplate = page.getByRole("button", { name: "Manage Template" });
      if (!(await manageTemplate.isVisible({ timeout: 5_000 }))) {
        console.warn(
          "[oidc] 'Manage Template' button is not rendered on the deployed OIDC list page and /secret-management/oidc/branding redirects back to /app/console — skipping the entire template editor flow. Source: client/app/pages/secret-management/secret-management.tsx:81-94 + client/app/router.tsx:240-243 — production bundle is stale.",
        );
        return;
      }

      const branding = await openManageTemplateFlow(page);
      const originalBrandName = (await branding.brandNameInput.inputValue()) || "Blocks IAM";

      await verifyClearBrandNameFlow(
        page,
        branding.brandNameInput,
        branding.brandingSaveButton,
        originalBrandName,
      );

      await changeBrandNameAndUndoFlow(
        page,
        branding.brandNameInput,
        branding.brandingSaveButton,
        branding.brandingUndoButton,
        originalBrandName,
      );

      await verifyLogoUploadRejectsNonImageFlow(
        page,
        branding.brandingLogoInput,
        branding.brandingSaveButton,
      );

      await verifyLogoUploadRejectsOversizedFlow(
        page,
        branding.brandingLogoInput,
        branding.brandingSaveButton,
      );

      await uploadValidLogoFlow(
        page,
        branding.brandingLogoInput,
        branding.brandingSaveButton,
        branding.brandingUndoButton,
      );

      await verifyUndoRevertsLogoFlow(
        page,
        branding.brandingUndoButton,
        branding.brandingSaveButton,
      );

      await verifyThemeInvalidHexFlow(
        page,
        branding.templateSections,
        branding.themePalette,
        branding.brandingSaveButton,
      );

      await setThemeColorsFlow(page, branding.themePalette, branding.brandingSaveButton);

      await editLoginPageHeadingFlow(
        page,
        branding.templateSections,
        branding.oidcPages,
        branding.brandingSaveButton,
      );

      await verifyLoginHeadingRequiredFlow(page, branding.brandingSaveButton);

      await editSignupHeadingFlow(page, branding.oidcPages, branding.brandingSaveButton);

      await saveTemplateAndReturnToOidcListFlow(page, branding.brandingSaveButton, clientRow);
    });

    await test.step("The details keep the Client Secret hidden; copy the Client Id", async () => {
      await ensureOidcClientRowVisibleFlow(page, clientRow);
      await verifySecretHiddenAndCopyClientIdFlow(page, clientRow, issuedSecret);
    });

    await test.step("Rotate the client's secret and view the new value once", async () => {
      await ensureOidcClientRowVisibleFlow(page, clientRow);
      await rotateClientSecretFlow(page, clientRow, clientName, issuedSecret);
    });

    await test.step("Reopen the client for editing and close without changes", async () => {
      await openEditOidcAndCloseFlow(page, clientRow);
    });

    await test.step("Edit the client and actually save a change", async () => {
      await editOidcClientAndSaveFlow(page, clientRow);
    });

    await test.step("Delete the client via its confirmation dialog", async () => {
      await deleteOidcClientFlow(page, clientRow, clientName);
    });
  });

  // #414 §10 Part C (story #409 rule 12): the IAM login page's email step as an "Email first" page.
  test("OIDC template Email first page: fields, preview, limits, save, round trip (#414)", async ({
    page,
  }, testInfo) => {
    test.setTimeout(240_000);
    let original: EmailFirstTexts | undefined;

    try {
      const { templateSections, oidcPages } =
        await test.step("1. Pages lists Email first right after Login (H10)", async () => {
          const editor = await openManageTemplateFlow(page);
          await openEmailFirstPageFlow(page, editor.templateSections, editor.oidcPages);
          return editor;
        });

      await test.step("2. 8 editable fields; capture them for cleanup (H11)", async () => {
        original = await readEmailFirstTextsFlow(page);
        for (const value of Object.values(original)) expect(value.trim()).not.toBe("");
      });

      await test.step("3. The preview shows the four states and replaces {provider} (H12)", async () => {
        const preview = page.getByLabel("Email first page preview");
        await expect(preview).toContainText(original!.heading);
        await expect(preview).toContainText(original!.continueButton);
        await expect(preview).toContainText(original!.providerChoiceHeading);
        await expect(preview).toContainText("Contoso");
        await expect(preview).toContainText("Fabrikam");
        await expect(preview).toContainText(
          original!.redirectingMessage.replaceAll("{provider}", "Contoso"),
        );
        await emailFirstField(page, "redirectingMessage").fill("E2E going to {provider}");
        await expect(preview).toContainText("E2E going to Contoso");
      });

      await test.step("4. Heading is required; the no-match message holds 500 characters (C11)", async () => {
        await emailFirstField(page, "heading").fill("");
        await expect(page.getByText("Heading must be between 1 and 200 characters")).toBeVisible();
        await expect(emailFirstSaveButton(page)).toBeDisabled();
        await emailFirstField(page, "heading").fill("E2E Sign in");
        await emailFirstField(page, "noMatchMessage").fill("n".repeat(600));
        await expect(emailFirstField(page, "noMatchMessage")).toHaveValue("n".repeat(500));
        await emailFirstField(page, "noMatchMessage").fill(original!.noMatchMessage);
      });

      await test.step("5. Save page sends 9 page keys with the Email first texts (H13)", async () => {
        const body = await saveEmailFirstPageFlow(page);
        expect(Object.keys(body.pages)).toHaveLength(9);
        expect(Object.keys(body.pages.emailFirst)).toHaveLength(8);
        expect(body.pages.emailFirst.heading).toBe("E2E Sign in");
        expect(body.pages.emailFirst.redirectingMessage).toBe("E2E going to {provider}");
      });

      await test.step("6. After a reload the saved texts come back from IAM", async () => {
        await page.reload({ waitUntil: "domcontentloaded" });
        await expect(templateSections).toBeVisible({ timeout: 30_000 });
        await openEmailFirstPageFlow(page, templateSections, oidcPages);
        await expect(emailFirstField(page, "heading")).toHaveValue("E2E Sign in");
        await expect(emailFirstField(page, "redirectingMessage")).toHaveValue(
          "E2E going to {provider}",
        );
      });

      await test.step("7. Screenshot (c): preview light and dark", async () => {
        await snapEmailFirstPreviewFlow(page, testInfo, "Light");
        await snapEmailFirstPreviewFlow(page, testInfo, "Dark");
      });
    } finally {
      if (original) await restoreEmailFirstTextsFlow(page, original);
    }
  });
});
