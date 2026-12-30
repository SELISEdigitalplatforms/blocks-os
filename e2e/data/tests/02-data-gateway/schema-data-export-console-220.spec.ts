import fs from "fs";
import path from "path";
import { expect, type Page, type Route } from "@playwright/test";
import { test } from "../../support/test-base";
import { clickDataAreaLink, openEnvironment } from "../../support/navigation";
import { openDataGateway, selectSchema } from "../../support/open-data-gateway";
import {
  deleteSchemas,
  legacySchemaDocument,
  publishPendingSchemas,
  toasts,
  writeLegacySchemaFile,
} from "../../support/schema-helpers";
import { pathEndsWith } from "../../support/schema-exchange";
import { ImportSchemaModal } from "../../components/ImportSchemaModal";
import { DataTabRecordActions } from "../../components/DataTabRecordActions";

/**
 * #346 (Data Gateway schema data export, console; story #220) §10 steps 1-5. Step 6 is the
 * unchanged schema-export-modal.spec.ts, run alongside this file (C14).
 *
 * Runs on dev after both phases are merged. Precondition (Rule 8): the
 * `blocks-data::schema-exchange::export-data` permission row is seeded on dev with a role of the
 * suite's account (docs/rollout.md). Without it the export request answers 403 and the test is
 * skipped as blocked, not failed.
 *
 * Not covered here (§10): the ready-elsewhere path (H6, H7, C9, C10) needs leaving the project
 * without a page reload, and a reload drops the pending export by design (C11); the listener's
 * component tests cover it.
 */

const runId = Date.now();
const schema = `E2eDataExport${runId}`;
const titles = ["r1", "r2", "r3"];
const createdSchemas: string[] = [];
const createdFiles: string[] = [];
const BLOCKED_REASON = "blocked: permission row not seeded (Rule 8)";
/** This run's export file only (`<schema>_data_<yyyyMMddHHmmss>.json` anywhere in the URL), never an older run's. */
const FILE_STAMP = /^\d{14}\.json/;
const isExportFile = (url: URL) => {
  // The schema name and the stamp are plain ASCII, so the URL needs no decoding.
  const prefix = `${schema}_data_`;
  const at = url.href.indexOf(prefix);
  return at >= 0 && FILE_STAMP.test(url.href.slice(at + prefix.length));
};

type ExportFile = { count: number; records: Array<Record<string, unknown>> };

/**
 * Captures the data export file the console downloads (pattern of schema-exchange.ts
 * armExportFileCapture). The listener anchor-clicks the storage URL; the navigation is answered
 * with 204 No Content, so the browser stays on the console page (its toast stays checkable) while
 * the URL is kept and the file is fetched with page.request.
 */
async function armDataExportFileCapture(page: Page) {
  let url: string | null = null;
  const handler = (route: Route) => {
    url = route.request().url();
    return route.fulfill({ status: 204 });
  };
  await page.route(isExportFile, handler);
  return {
    url: async (timeout: number): Promise<string> => {
      await expect
        .poll(() => url, {
          timeout,
          message: "the data export file URL (schema-export notification)",
        })
        .not.toBeNull();
      await page.unroute(isExportFile, handler);
      return url as unknown as string;
    },
    dispose: () => page.unroute(isExportFile, handler).catch(() => undefined),
  };
}

test.describe("feature: schema data export from the Data tab (#346)", () => {
  // Import + publish, an export job and up to 180 s for its file.
  test.setTimeout(600_000);

  let origin = "";
  let headers: Record<string, string> = {};

  test.afterEach(async ({ page }) => {
    for (const fileId of createdFiles.splice(0)) {
      await page.request
        .post(`${origin}/api/data/files/delete-file`, {
          headers,
          data: { fileId, permanent: true },
          failOnStatusCode: false,
        })
        .catch(() => undefined);
    }
    await deleteSchemas(page, createdSchemas.splice(0));
  });

  test("Export data downloads the records without PII on another page; disabled at 0 records; failure toast (#346 §10 steps 1-5)", async ({
    page,
  }) => {
    await openEnvironment(page);
    await page.setViewportSize({ width: 1440, height: 900 });
    const ui = new DataTabRecordActions(page);
    const exportButton = () => page.getByRole("button", { name: "Export data", exact: true });

    const openDataTab = async () => {
      expect(await selectSchema(page, schema)).toBe(true);
      await ui.openDataTab();
      // Right after seeding the tab can still read an empty list: refresh until the rows show.
      await expect(async () => {
        if (await page.getByText("This schema has no records yet.").isVisible()) {
          await ui.refreshButton().click();
        }
        await expect(ui.rowMenus()).toHaveCount(titles.length, { timeout: 5_000 });
      }).toPass({ timeout: 60_000 });
    };

    await test.step("Step 1a: import and publish the schema with Title and Secret (PII)", async () => {
      const filePath = writeLegacySchemaFile(path.join(test.info().outputDir, `${schema}.json`), [
        legacySchemaDocument(schema, [
          { Name: "Title", Type: "String" },
          { Name: "Secret", Type: "String" },
        ]),
      ]);
      const docs = JSON.parse(fs.readFileSync(filePath, "utf8")) as Array<{
        Fields: Array<Record<string, unknown>>;
      }>;
      for (const field of docs[0].Fields) {
        if (field.Name === "Secret") field.IsPIIData = true;
      }
      fs.writeFileSync(filePath, JSON.stringify(docs));

      createdSchemas.push(schema);
      await openDataGateway(page);
      const modal = new ImportSchemaModal(page);
      await modal.open();
      const preview = await modal.chooseAndReview(filePath);
      origin = new URL(preview.url()).origin;
      headers = Object.fromEntries(
        Object.entries(await preview.allHeaders()).filter(
          ([key]) => key === "authorization" || key.startsWith("x-") || key === "content-type",
        ),
      );
      await modal.expectRowStatus(schema, "New");
      await modal.importSelected();
      await expect(modal.getResultGroup("created")).toContainText(schema, { timeout: 90_000 });
      await modal.close();
      await publishPendingSchemas(page, schema);
    });

    await test.step("Step 1b: add 3 records once the gateway serves the schema", async () => {
      await expect
        .poll(
          async () =>
            (
              await page.request.post(`${origin}/api/data/gateway/${schema}:query`, {
                headers,
                data: { paging: { pageNo: 1, pageSize: 1 } },
                failOnStatusCode: false,
              })
            ).status(),
          { timeout: 120_000, intervals: [2_000, 5_000] },
        )
        .toBe(200);
      const response = await page.request.post(`${origin}/api/data/gateway:batch`, {
        headers,
        data: {
          atomic: false,
          operations: [
            {
              op: "insert",
              schema,
              input: titles.map((Title) => ({ Title, Secret: `secret-${runId}-${Title}` })),
            },
          ],
        },
        failOnStatusCode: false,
      });
      expect(response.status(), "insert batch status").toBe(200);
    });

    let fileId = "";
    const capture = await armDataExportFileCapture(page);
    try {
      await test.step("Step 2: Export data is enabled; the click posts only schemaName and messageCoRelationId; start toast (H1, H2, H3)", async () => {
        await openDataTab();
        // H1: enabled once records are shown.
        await expect(exportButton()).toBeEnabled();
        const exportResponse = page.waitForResponse(
          (r) =>
            r.request().method() === "POST" &&
            pathEndsWith(r.url(), "/schema-exchange/export-data"),
          { timeout: 30_000 },
        );
        await exportButton().click();
        const response = await exportResponse;
        test.skip(response.status() === 403, BLOCKED_REASON);

        // H2: exactly { schemaName, messageCoRelationId }: no filter, sort, projection or project key.
        const body = response.request().postDataJSON() as Record<string, unknown>;
        expect(Object.keys(body).sort()).toEqual(["messageCoRelationId", "schemaName"]);
        expect(body.schemaName).toBe(schema);
        expect(typeof body.messageCoRelationId).toBe("string");

        const result = (await response.json()) as {
          isSuccess?: boolean;
          data?: { itemId?: string };
        };
        expect(result.isSuccess).toBe(true);
        fileId = result.data?.itemId ?? "";
        expect(fileId).toBeTruthy();
        createdFiles.push(fileId);
        // H3: the start toast.
        await expect(toasts(page).filter({ hasText: "Export in progress" })).toBeVisible();
      });

      await test.step("Step 3: on the Storage page the file downloads with the success toast; 3 records, no Secret (H4, H5)", async () => {
        // H5: leave the Data tab before the job finishes, without a page reload.
        await clickDataAreaLink(page, "Storage");
        const url = await capture.url(180_000);
        // H4: the success toast on the page the user moved to.
        await expect(
          toasts(page).filter({ hasText: "Data export downloaded successfully." }),
        ).toBeVisible();
        // The URL may be issued before the worker's upload has finished: retry the fetch briefly.
        let file: ExportFile | null = null;
        await expect(async () => {
          const download = await page.request.get(url, { failOnStatusCode: false });
          expect(download.status(), "file download status").toBe(200);
          file = (await download.json()) as ExportFile;
        }).toPass({ timeout: 60_000, intervals: [5_000] });
        const exported = file as unknown as ExportFile;
        expect(exported.count).toBe(titles.length);
        expect(exported.records.map((r) => r.Title).sort()).toEqual(titles);
        for (const record of exported.records) {
          expect(record).not.toHaveProperty("Secret");
        }
      });
    } finally {
      await capture.dispose();
    }

    await test.step("Step 4: a filter that matches nothing disables Export data (C1)", async () => {
      await clickDataAreaLink(page, "Data Gateway");
      await openDataTab();
      await page.getByRole("button", { name: "Filter", exact: true }).click();
      const popover = page.getByRole("dialog").filter({ hasText: "Filters" });
      if ((await popover.getByRole("combobox").count()) === 0) {
        await popover.getByRole("button", { name: "Add condition" }).click();
      }
      await popover.getByRole("combobox").nth(0).click();
      await page.getByRole("option", { name: "Title", exact: true }).click();
      await popover.getByRole("combobox").nth(1).click();
      await page.getByRole("option", { name: "equals", exact: true }).click();
      await popover.getByPlaceholder("Value").fill(`no-such-title-${runId}`);
      await popover.getByRole("button", { name: "Apply", exact: true }).click();
      await expect(page.getByText("No data found")).toBeVisible({ timeout: 30_000 });
      await expect(exportButton()).toBeDisabled();
    });

    await test.step("Step 5: a failing export request shows the failure toast (C3)", async () => {
      await page.getByRole("button", { name: "Reset", exact: true }).click();
      await expect(ui.rowMenus()).toHaveCount(titles.length, { timeout: 30_000 });
      const fail = (route: Route) =>
        route.fulfill({
          status: 500,
          contentType: "application/json",
          body: JSON.stringify({ isSuccess: false }),
        });
      await page.route("**/schema-exchange/export-data", fail);
      try {
        await exportButton().click();
        await expect(
          toasts(page).filter({ hasText: "Data export failed. Please try again." }),
        ).toBeVisible();
      } finally {
        await page.unroute("**/schema-exchange/export-data", fail);
      }
    });
  });
});
