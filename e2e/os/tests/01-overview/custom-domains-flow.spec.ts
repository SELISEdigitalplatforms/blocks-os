import { type Page, expect } from "@playwright/test";
import { test } from "../../../support/test-base";
import { openOsDashboard } from "../../../support/os-helpers";
import {
  type CustomDomainStubs,
  ONE,
  TWO,
  checklistBox,
  checklistRow,
  customDomainLinks,
  customDomainsDialog,
  openCustomDomainsDialog,
  repositoriesSection,
  repositoryRow,
  stubCustomDomainsApi,
} from "../../pages/overview/custom-domains";

// Spec #330 §10 — several custom domains per repository, and the domain delete guard.
// Steps 1–6 run against stubs (spec A7) and change nothing on the server. Step 7, the real guard
// path for a domain no repository uses, is the existing `overview` feature (overview-flow.spec.ts).

const DESKTOP = { width: 1440, height: 900 };
const MOBILE = { width: 390, height: 844 };

const IN_USE_MESSAGE =
  "https://one.e2e.example.com is a custom domain of e2e/two. Deleting it removes its proxy site and certificate, so that app would go offline. Remove it from the repository first, then delete it here.";

async function screenshot(page: Page, name: string) {
  await page.screenshot({ path: test.info().outputPath(`${name}.png`), fullPage: true });
}

/** Step 1 — the Repositories table (T1–T4). */
async function verifyRepositoriesTable(page: Page, viewport: string) {
  // The column header reads "Custom domains" (T1–T4).
  await expect(
    repositoriesSection(page).getByRole("columnheader", { name: "Custom domains" }),
  ).toBeVisible({ timeout: 20000 });

  // T1: no domain -> "Set", and the pencil is disabled.
  const none = repositoryRow(page, "e2e/none");
  await expect(none.getByRole("button", { name: "Set" })).toBeVisible();
  await expect(none.getByRole("button", { name: "Edit custom domains" })).toBeDisabled();

  // H1: both domains as host links in stored order, the first marked Primary.
  const two = repositoryRow(page, "e2e/two");
  await expect(two.getByRole("link")).toHaveText(["one.e2e.example.com", "two.e2e.example.com"]);
  await expect(two.getByRole("link").first()).toHaveAttribute("href", ONE);
  await expect(two.getByText("Primary", { exact: true })).toBeVisible();

  // H2: two hosts and "+3 more"; H3: all five and "Show less", then collapsed again.
  const five = repositoryRow(page, "e2e/five");
  expect(await customDomainLinks(five)).toEqual(["a.e2e.example.com", "b.e2e.example.com"]);
  const more = five.getByRole("button", { name: "+3 more" });
  await expect(more).toHaveAttribute("aria-expanded", "false");
  await screenshot(page, `t1-t3-repositories-${viewport}`);
  await more.click();
  await expect(five.getByRole("link")).toHaveCount(5);
  const less = five.getByRole("button", { name: "Show less" });
  await expect(less).toHaveAttribute("aria-expanded", "true");
  await screenshot(page, `t4-repositories-expanded-${viewport}`);
  await less.click();
  await expect(five.getByRole("link")).toHaveCount(2);
}

/** Step 3 — order and save (H5, H6, H7), starting from the "Set" dialog of e2e/none. */
async function tickTwoThenOneAndSave(page: Page, stubs: CustomDomainStubs, viewport: string) {
  await checklistBox(page, TWO).click();
  await checklistBox(page, ONE).click();
  // H5: ticking appends, so Primary stays on the first ticked domain.
  await expect(checklistRow(page, TWO).getByText("Primary", { exact: true })).toBeVisible();
  await expect(checklistRow(page, ONE).getByText("Primary", { exact: true })).toHaveCount(0);
  await screenshot(page, `d2-dialog-ticked-${viewport}`);

  const sentBefore = stubs.repoUpdates.length;
  await customDomainsDialog(page).getByRole("button", { name: "Save" }).click();

  // H7: the success toast, and the dialog closes.
  // exact: the toast library also announces "Notification Success…" in a live region for part of
  // the toast's lifetime, so a substring match can resolve to two elements.
  await expect(page.getByText("Custom domains saved", { exact: true })).toBeVisible({
    timeout: 15000,
  });
  await expect(customDomainsDialog(page)).toBeHidden();
  // H6: one request carrying the ticked list, in order, and never the single field.
  expect(stubs.repoUpdates).toHaveLength(sentBefore + 1);
  const entry = (stubs.repoUpdates.at(-1)?.repoWithDomains as Record<string, unknown>[])[0];
  expect(entry.customDeploymentDomains).toEqual([TWO, ONE]);
  expect(entry).not.toHaveProperty("customDeploymentDomain");
}

/** Step 6 — the delete guard's refusal (H10, H12). */
async function deleteOneIsRefused(page: Page, stubs: CustomDomainStubs, viewport: string) {
  stubs.answerProjectUpdate({
    isSuccess: false,
    errors: { domain_used_by_repository: IN_USE_MESSAGE },
  });
  const search = page.getByPlaceholder("Search domains...");
  await search.fill("one.e2e.example.com");
  const domainRow = page.locator("section#domains").getByRole("row").filter({ hasText: ONE });
  await domainRow.getByTitle("Delete domain").click();
  await expect(page.getByRole("heading", { name: "Delete Domain" })).toBeVisible();
  await page.getByRole("button", { name: "Delete", exact: true }).last().click();

  // H10: "Can't delete this domain" with the server's message and both buttons.
  const guard = page.getByRole("alertdialog");
  await expect(guard).toBeVisible({ timeout: 15000 });
  await expect(guard.getByRole("heading", { name: "Can't delete this domain" })).toBeVisible();
  await expect(guard.getByText(IN_USE_MESSAGE)).toBeVisible();
  await expect(guard.getByRole("button", { name: "Close" })).toBeVisible();
  await expect(guard.getByRole("button", { name: "Go to Repositories" })).toBeVisible();
  await screenshot(page, `g1-cannot-delete-${viewport}`);
  expect(stubs.projectUpdates.at(-1)).toMatchObject({ applicationDomain: ONE });

  // H12: "Go to Repositories" closes the dialog and brings the Repositories section into view.
  await guard.getByRole("button", { name: "Go to Repositories" }).click();
  await expect(guard).toBeHidden();
  await expect(repositoriesSection(page)).toBeInViewport({ timeout: 10000 });
  // The domain is still listed.
  await expect(domainRow).toHaveCount(1);
}

test.describe("custom domains (#330)", () => {
  test("Custom domains: table, checklist, removal warnings, row refusal and the delete guard", async ({
    page,
  }) => {
    test.setTimeout(180_000);
    await page.setViewportSize(DESKTOP);
    const stubs = await stubCustomDomainsApi(page);
    await openOsDashboard(page);

    await test.step("1. Table: Set, Primary, +N more and Show less (T1–T4, H1–H3)", async () => {
      await verifyRepositoriesTable(page, "desktop");
    });

    await test.step("2. Dialog options: verified custom domains only, Save disabled (H4, C1, C3)", async () => {
      await openCustomDomainsDialog(page, "e2e/none", "set");
      const dialog = customDomainsDialog(page);
      await expect(dialog.getByRole("heading", { name: "Custom domains" })).toBeVisible();
      await expect(dialog.getByRole("checkbox")).toHaveCount(2);
      await expect(checklistBox(page, ONE)).toHaveAttribute("aria-checked", "false");
      await expect(checklistBox(page, TWO)).toHaveAttribute("aria-checked", "false");
      await expect(dialog.getByText("plat.dev.slsblx.com")).toHaveCount(0);
      await expect(dialog.getByText("pending.e2e.example.com")).toHaveCount(0);
      await expect(dialog.getByRole("button", { name: "Save" })).toBeDisabled();
      await screenshot(page, "d1-dialog-open-desktop");
    });

    await test.step("3. Tick two then one, Save sends them in that order (H5, H6, H7)", async () => {
      await tickTwoThenOneAndSave(page, stubs, "desktop");
    });

    await test.step("4. Removal warnings and an empty list (H8, H9)", async () => {
      await openCustomDomainsDialog(page, "e2e/two", "edit");
      const dialog = customDomainsDialog(page);
      await checklistBox(page, ONE).click();
      // H8: the D3 warning names the unticked domain, and Primary moves to the next one.
      await expect(
        dialog.getByText(
          `${ONE} stays live until this repository's next deployment. To move it to another repository, redeploy this one first.`,
        ),
      ).toBeVisible();
      await expect(checklistRow(page, TWO).getByText("Primary", { exact: true })).toBeVisible();
      await screenshot(page, "d3-dialog-removal-warning-desktop");

      // H9: unticking the last one shows the D4 warning, and Save sends [].
      await checklistBox(page, TWO).click();
      await expect(
        dialog.getByText(/^This repository will have no custom domain after its next deployment\./),
      ).toBeVisible();
      await screenshot(page, "d4-dialog-none-left-desktop");
      stubs.answerRepoUpdate({ isSuccess: true, statusCode: 200, errors: null });
      await dialog.getByRole("button", { name: "Save" }).click();
      await expect(page.getByText("Custom domains saved").first()).toBeVisible({ timeout: 15000 });
      const entry = (stubs.repoUpdates.at(-1)?.repoWithDomains as Record<string, unknown>[])[0];
      expect(entry.customDeploymentDomains).toEqual([]);
    });

    await test.step("5. A refused row shows its message and nothing is saved (C4)", async () => {
      const refusal =
        "two.e2e.example.com is already used by another repository. Remove it there first.";
      stubs.answerRepoUpdate({
        isSuccess: false,
        statusCode: 400,
        message: "Custom domains not saved.",
        errors: { "two.e2e.example.com": refusal },
      });
      await openCustomDomainsDialog(page, "e2e/two", "edit");
      const dialog = customDomainsDialog(page);
      await checklistBox(page, ONE).click();
      await dialog.getByRole("button", { name: "Save" }).click();

      await expect(dialog.getByText(refusal)).toBeVisible({ timeout: 15000 });
      await expect(checklistBox(page, TWO)).toHaveAttribute("aria-invalid", "true");
      await expect(dialog.getByText("Nothing was saved.")).toBeVisible();
      await expect(dialog).toBeVisible();
      await screenshot(page, "d6-dialog-row-refused-desktop");
      await page.keyboard.press("Escape");
      await expect(dialog).toBeHidden();
    });

    await test.step("6. Deleting a domain a repository uses is refused (H10, H12)", async () => {
      await deleteOneIsRefused(page, stubs, "desktop");
    });
  });

  test("Custom domains at 390×844: table, order and save, and the delete guard", async ({
    page,
  }) => {
    test.setTimeout(180_000);
    // Open the dashboard at desktop width, then switch to 390×844 (S3). At mobile width the
    // shared ready check's text match resolves to the sidebar's hidden hover tooltip first.
    await page.setViewportSize(DESKTOP);
    const stubs = await stubCustomDomainsApi(page);
    await openOsDashboard(page);
    await page.setViewportSize(MOBILE);
    await expect(page.getByRole("heading", { level: 1 })).toBeVisible();

    await test.step("1. Table (T1–T4, H1–H3)", async () => {
      await verifyRepositoriesTable(page, "mobile");
    });

    await test.step("3. Tick two then one and save (H5, H6, H7)", async () => {
      await openCustomDomainsDialog(page, "e2e/none", "set");
      await tickTwoThenOneAndSave(page, stubs, "mobile");
    });

    await test.step("6. The delete guard (H10, H12)", async () => {
      await deleteOneIsRefused(page, stubs, "mobile");
    });
  });
});
