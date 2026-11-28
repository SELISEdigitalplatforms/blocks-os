import path from "path";
import { expect, type Locator } from "@playwright/test";
import { test } from "../../support/test-base";
import { openEnvironment } from "../../support/navigation";
import { openDataGateway } from "../../support/open-data-gateway";
import { legacySchemaDocument, writeLegacySchemaFile } from "../../support/schema-helpers";
import { ImportSchemaModal } from "../../components/ImportSchemaModal";

/**
 * #132 (import review: highlighted diffs, Compare JSON, readable added/removed items) §10 steps 1-8.
 * Drift on top of #132: dev commit 124810c5 (PR #134) gives Compare JSON the accessible name of its
 * visible text — "Compare JSON for {name}" closed, "Hide JSON for {name}" open (the spec said the
 * name stays the same) — folds unchanged diff lines (hideUnchangedRegions) and pins the diff
 * editors' aria labels. Nothing is imported in steps 2-8; e2e_cmp_<ts> lives in the suite's shared
 * project (suite teardown, as #100 E2E-1).
 */

const ts = Date.now();
const name = `e2e_cmp_${ts}`;

function v1() {
  return legacySchemaDocument(
    name,
    [
      { Name: "code", Type: "String" },
      { Name: "status", Type: "Enum", EnumValues: ["draft", "live"] },
    ],
    { Description: "Compare JSON test" },
  );
}

function v2() {
  return legacySchemaDocument(
    name,
    [
      { Name: "code", Type: "String" },
      { Name: "status", Type: "Enum", EnumValues: ["draft", "live", "archived"] },
      { Name: "note", Type: "String" },
    ],
    { Description: "Compare JSON test\nSecond line" },
  );
}

const diffEditors = (scope: Locator) => scope.locator(".monaco-diff-editor");
const modifiedSide = (editor: Locator) => editor.locator(".editor.modified");

test.describe("feature: import review diffs and Compare JSON (#132)", () => {
  test.setTimeout(300_000);

  test("changed values open as highlighted diffs, Compare JSON shows the whole schema, added items read as lines (#132 §10 steps 1-8)", async ({
    page,
  }) => {
    // Recovers an expired suite session (fix-r5: a late test landed on /login) before the first step.
    await openEnvironment(page);
    await page.setViewportSize({ width: 1440, height: 900 });
    const out = test.info().outputDir;
    const v1Path = writeLegacySchemaFile(path.join(out, "v1.json"), [v1()]);
    const v2Path = writeLegacySchemaFile(path.join(out, "v2.json"), [v2()]);
    const modal = new ImportSchemaModal(page);
    const dialog = modal.getDialog();
    const consoleErrors: string[] = [];
    page.on("console", (message) => {
      if (message.type() === "error") consoleErrors.push(message.text());
    });

    await test.step("#132 step 1: import v1 (New), then preview v1 again until it is Unchanged", async () => {
      await openDataGateway(page);
      await modal.open();
      await modal.chooseAndReview(v1Path);
      await modal.expectRowStatus(name, "New");
      await modal.importSelected();
      await expect(modal.getStarted().or(modal.getResultGroup("created"))).toBeVisible({
        timeout: 15_000,
      });
      // Independent of the Done step: the schema is written by the Worker.
      await expect(async () => {
        await modal.close();
        await modal.open();
        await modal.chooseAndReview(v1Path);
        await modal.expectRowStatus(name, "Unchanged", 5_000);
      }).toPass({ timeout: 60_000 });
    });

    const monacoRequests: string[] = [];
    const applies: string[] = [];
    await test.step("#132 step 2: v2 is Changed; closed diffs, Compare JSON and no editor yet (H2, H10, C10, C11, C12)", async () => {
      await modal.close();
      await page.reload({ waitUntil: "domcontentloaded" });
      await openDataGateway(page);
      await modal.open();
      page.on("request", (request) => {
        if (/monaco|editor\.(api|main)|\.worker/i.test(request.url()))
          monacoRequests.push(request.url());
        // Steps 2-8 import nothing.
        if (
          request.method() === "POST" &&
          new URL(request.url()).pathname.endsWith("/schema-exchange/import")
        )
          applies.push(request.url());
      });
      await modal.chooseAndReview(v2Path);
      await modal.expectRowStatus(name, "Changed");
      await modal.getShowChangesButton(name).click();
      const box = await dialog.boundingBox();
      expect(box?.width ?? 0, "review dialog width at 1440x900 (H10)").toBeGreaterThan(640);

      for (const label of ["description", "Field status: enum values"]) {
        const toggle = dialog.getByRole("button", { name: `Show diff for ${label}`, exact: true });
        await expect(toggle).toBeVisible();
        await expect(toggle).toHaveAttribute("aria-expanded", "false");
      }
      // Located by accessible name: "Compare JSON for {name}" while closed (124810c5).
      await expect(
        dialog.getByRole("button", { name: `Compare JSON for ${name}`, exact: true }),
      ).toBeVisible();
      await expect(diffEditors(dialog)).toHaveCount(0);
      expect(monacoRequests, "Monaco requests before the first diff (C12, best effort)").toEqual(
        [],
      );
    });

    await test.step("#132 step 3: the enum diff mounts one editor with named sides and highlighted lines (H1, H2, H11, H14, C11)", async () => {
      await dialog
        .getByRole("button", { name: "Show diff for Field status: enum values", exact: true })
        .click();
      await expect(diffEditors(dialog)).toHaveCount(1, { timeout: 30_000 });
      await expect(
        dialog.getByRole("textbox", { name: "Current value of Field status: enum values" }),
      ).toHaveCount(1);
      await expect(
        dialog.getByRole("textbox", { name: "Incoming value of Field status: enum values" }),
      ).toHaveCount(1);
      const modified = modifiedSide(diffEditors(dialog).first());
      await expect(modified.locator(".view-line")).toHaveCount(5, { timeout: 15_000 });
      // Monaco computes the diff asynchronously after mounting (fix-r7 read 0 right away): wait for it.
      const inserts = modified.locator(".line-insert");
      await expect
        .poll(() => inserts.count(), { message: "highlighted lines on the modified side" })
        .toBeGreaterThanOrEqual(1);
      expect(await inserts.count()).toBeLessThanOrEqual(2);
      await expect(
        dialog.getByText("Left: mine (here now), right: incoming (file)").first(),
      ).toBeVisible();
    });

    await test.step("#132 step 4: the description diff opens from the keyboard; Tab leaves the editor (C17)", async () => {
      const toggle = dialog.getByRole("button", { name: "Show diff for description", exact: true });
      await toggle.focus();
      await page.keyboard.press("Enter");
      const opened = dialog.getByRole("button", { name: "Hide diff for description", exact: true });
      await expect(opened).toHaveAttribute("aria-expanded", "true");
      await expect(diffEditors(dialog)).toHaveCount(2, { timeout: 30_000 });
      const row = dialog.getByTestId("import-change-row").filter({
        has: page.getByRole("button", { name: "Hide diff for description", exact: true }),
      });
      const modified = modifiedSide(row.locator(".monaco-diff-editor"));
      await expect(modified).toContainText("Second line");
      await modified.locator(".view-lines").click();
      await page.keyboard.press("Tab");
      expect(
        await page.evaluate(() => document.activeElement?.closest(".monaco-diff-editor") === null),
        "focus left the diff editor after Tab",
      ).toBe(true);
    });

    await test.step("#132 step 5: Compare JSON opens a third editor with named sides; Hide JSON closes it (H6, H7, H11)", async () => {
      const compare = dialog.getByRole("button", { name: `Compare JSON for ${name}`, exact: true });
      await compare.click();
      // 124810c5: open, the accessible name follows the visible text "Hide JSON".
      const hide = dialog.getByRole("button", { name: `Hide JSON for ${name}`, exact: true });
      await expect(hide).toHaveAttribute("aria-expanded", "true");
      await expect(hide).toHaveText("Hide JSON");
      await expect(diffEditors(dialog)).toHaveCount(3, { timeout: 30_000 });
      await expect(dialog.getByRole("textbox", { name: `Current schema ${name}` })).toHaveCount(1);
      await expect(dialog.getByRole("textbox", { name: `Incoming schema ${name}` })).toHaveCount(1);
      const controls = await hide.getAttribute("aria-controls");
      const compareEditor = dialog.locator(`[id="${controls}"] .monaco-diff-editor`);
      const modified = modifiedSide(compareEditor);
      // The whole schema is long (fix-r8: over 1000 lines with the system fields) and Monaco renders
      // only the lines in view; 124810c5 folds the unchanged ones. Scroll the modified side and collect
      // what it shows until both changed values and a highlighted line have been seen.
      let seen = "";
      let inserts = 0;
      await modified.hover();
      await expect(async () => {
        seen += await modified.innerText();
        inserts = Math.max(inserts, await modified.locator(".line-insert").count());
        if (!(seen.includes('"archived"') && seen.includes('"note"') && inserts > 0)) {
          await page.mouse.wheel(0, 150);
        }
        expect(seen).toContain('"archived"');
        expect(seen).toContain('"note"');
        expect(inserts).toBeGreaterThanOrEqual(1);
      }).toPass({ timeout: 30_000, intervals: [250] });
      await hide.click();
      await expect(compare).toHaveAttribute("aria-expanded", "false");
      await expect(diffEditors(dialog)).toHaveCount(2);
    });

    await test.step("#132 step 6: the added Field note reads as lines, with Show JSON / Hide JSON (H8, H9)", async () => {
      const note = dialog
        .getByTestId("import-review-group-fields")
        .getByTestId("import-review-change")
        .filter({ hasText: "Field note" });
      await expect(note).toHaveCount(1);
      await expect(note).toContainText("Incoming (file)");
      await expect(note).toContainText(/type:\s*String/i);
      await note.getByRole("button", { name: "Show JSON for Field note", exact: true }).click();
      const pre = note.locator("pre").filter({ hasText: '"name": "note"' });
      await expect(pre).toBeVisible();
      await note.getByRole("button", { name: "Hide JSON for Field note", exact: true }).click();
      await expect(pre).toBeHidden();
    });

    await test.step("#132 step 7: at 360x800 no horizontal scroll and the open diffs are inline (H13)", async () => {
      await page.setViewportSize({ width: 360, height: 800 });
      try {
        await expect
          .poll(() =>
            page.evaluate(
              () => document.documentElement.scrollWidth <= document.documentElement.clientWidth,
            ),
          )
          .toBe(true);
        await expect(
          dialog
            .getByText("Lines marked − are mine (here now), lines marked + are incoming (file)")
            .first(),
        ).toBeVisible({ timeout: 15_000 });
        await expect(dialog.locator(".monaco-diff-editor.side-by-side")).toHaveCount(0, {
          timeout: 15_000,
        });
      } finally {
        await page.setViewportSize({ width: 1440, height: 900 });
      }
    });

    await test.step("#132 step 8: no CSP console error (bundled Monaco); Cancel closes and nothing is imported", async () => {
      expect(
        consoleErrors.filter((e) => /Content Security Policy|Refused to load/.test(e)),
      ).toEqual([]);
      await modal.cancel();
      expect(applies, "apply requests in steps 2-8").toEqual([]);
    });
  });
});
