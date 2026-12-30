import fs from "fs";
import path from "path";
import { randomUUID } from "crypto";
import { expect } from "@playwright/test";
import { test } from "../../support/test-base";
import { openEnvironment } from "../../support/navigation";
import { openDataGateway, resolveDataProjectId } from "../../support/open-data-gateway";
import {
  deleteSchemas,
  legacySchemaDocument,
  publishPendingSchemas,
  writeLegacySchemaFile,
} from "../../support/schema-helpers";
import { ImportSchemaModal } from "../../components/ImportSchemaModal";

/**
 * #345 (Data Gateway schema data export, server; story #220) §10 steps 1-5.
 *
 * API-level: the schema is imported and published through the console, then the console's own
 * request headers (the import preview's) are replayed with page.request against the gateway, the
 * export endpoint and the file endpoints, as schema-import-api.spec.ts and rest-batch-252.spec.ts do.
 *
 * Precondition (Rule 8): the `blocks-data::schema-exchange::export-data` permission row is seeded on
 * dev with a role of the suite's account (docs/rollout.md, "Feature rollout: schema data export").
 * Without it the endpoint answers 403 and the test is skipped as blocked, not failed.
 */

const runId = Date.now();
const schema = `E2eExport${runId}`;
const total = 1050;
const createdSchemas: string[] = [];
const createdFiles: string[] = [];
const BLOCKED_REASON = "blocked: permission row not seeded (Rule 8)";

type ServiceResponse<T> = { isSuccess?: boolean; message?: string | null; data?: T | null };
type BatchBody = {
  success: boolean;
  results?: Array<{ status: string; itemIds?: string[]; totalImpactedData?: number }>;
};
type ExportFile = {
  format: string;
  formatVersion: number;
  schemaName: string;
  count: number;
  piiFieldsOmitted: string[];
  records: Array<Record<string, unknown>>;
};

test.describe("feature: schema data export (#345)", () => {
  // Import + publish, 1,050 inserts, an export job and up to 180 s of polling for its file.
  test.setTimeout(900_000);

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

  test("export every live record of one schema without PII; 404 and 400 refusals (#345 §10 steps 1-5)", async ({
    page,
  }) => {
    await openEnvironment(page);
    const gateway = () => `${origin}/api/data/gateway`;
    const exportData = async (schemaName: string) => {
      const response = await page.request.post(`${origin}/api/data/schema-exchange/export-data`, {
        headers,
        data: { schemaName, messageCoRelationId: randomUUID() },
        failOnStatusCode: false,
      });
      const body = (await response.json().catch(() => ({}))) as ServiceResponse<{
        acknowledged?: boolean;
        itemId?: string;
      }>;
      return { status: response.status(), body };
    };

    let deletedId = "";
    await test.step("Step 1a: import and publish E2eExport<runId> (name, phone PII, when)", async () => {
      const filePath = writeLegacySchemaFile(path.join(test.info().outputDir, `${schema}.json`), [
        legacySchemaDocument(schema, [
          { Name: "name", Type: "String" },
          { Name: "phone", Type: "String" },
          { Name: "when", Type: "DateTime" },
        ]),
      ]);
      const docs = JSON.parse(fs.readFileSync(filePath, "utf8")) as Array<{
        Fields: Array<Record<string, unknown>>;
      }>;
      for (const field of docs[0].Fields) {
        if (field.Name === "phone") field.IsPIIData = true;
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

    await test.step("Step 1b: wait until the gateway serves the schema", async () => {
      await expect
        .poll(
          async () =>
            (
              await page.request.post(`${gateway()}/${schema}:query`, {
                headers,
                data: { paging: { pageNo: 1, pageSize: 1 } },
                failOnStatusCode: false,
              })
            ).status(),
          { timeout: 120_000, intervals: [2_000, 5_000] },
        )
        .toBe(200);
    });

    await test.step("Step 1c: insert 1,050 records (batches of at most 1000), soft-delete one", async () => {
      const ids: string[] = [];
      for (let start = 0; start < total; start += 1000) {
        const input = Array.from({ length: Math.min(1000, total - start) }, (_, i) => ({
          name: `n${start + i}`,
          phone: `555-${runId}-${start + i}`,
          when: "2026-01-02T03:04:05Z",
        }));
        const response = await page.request.post(`${origin}/api/data/gateway:batch`, {
          headers,
          data: { atomic: false, operations: [{ op: "insert", schema, input }] },
          failOnStatusCode: false,
        });
        expect(response.status(), "insert batch status").toBe(200);
        const body = (await response.json()) as BatchBody;
        expect(body.results?.[0]?.status).toBe("OK");
        ids.push(...(body.results?.[0]?.itemIds ?? []));
      }
      expect(ids).toHaveLength(total);

      deletedId = ids[0];
      const deleted = await page.request.delete(
        `${gateway()}/${schema}/${encodeURIComponent(deletedId)}`,
        { headers, failOnStatusCode: false },
      );
      expect(deleted.status(), "soft delete status").toBe(200);
    });

    let fileId = "";
    await test.step("Step 2: POST export-data { schemaName } -> 200 with data.itemId (H1)", async () => {
      const { status, body } = await exportData(schema);
      test.skip(status === 403, BLOCKED_REASON);
      expect(status).toBe(200);
      expect(body.isSuccess).toBe(true);
      expect(body.data?.acknowledged).toBe(true);
      fileId = body.data?.itemId ?? "";
      expect(fileId).toBeTruthy();
      createdFiles.push(fileId);
    });

    let fileName = "";
    let file: ExportFile | null = null;
    await test.step("Step 3: poll get-file until a URL is returned, then fetch the file (H8)", async () => {
      const projectKey = headers["x-blocks-key"] ?? resolveDataProjectId(page) ?? "";
      let url = "";
      await expect
        .poll(
          async () => {
            const response = await page.request.get(
              `${origin}/api/data/files/get-file?FileId=${encodeURIComponent(fileId)}` +
                `&ProjectKey=${encodeURIComponent(projectKey)}`,
              { headers, failOnStatusCode: false },
            );
            const body = (await response.json().catch(() => null)) as {
              url?: string | null;
              name?: string | null;
            } | null;
            url = body?.url ?? "";
            fileName = body?.name ?? "";
            return url;
          },
          { timeout: 180_000, intervals: [5_000], message: "the export file URL" },
        )
        .not.toBe("");
      // The URL may be issued before the worker's PUT has finished: retry the download briefly.
      await expect(async () => {
        const download = await page.request.get(url, { failOnStatusCode: false });
        expect(download.status(), "file download status").toBe(200);
        file = (await download.json()) as ExportFile;
      }).toPass({ timeout: 60_000, intervals: [5_000] });
    });

    await test.step("Step 4: name, header, count, no PII, no deleted record, UTC dates, order (H2-H7, C6)", async () => {
      expect(fileName.startsWith(`${schema}_data_`), `file name ${fileName}`).toBe(true);
      expect(fileName.slice(`${schema}_data_`.length)).toMatch(/^\d{14}\.json$/);
      const exported = file as unknown as ExportFile;
      expect(exported.format).toBe("blocks.data.schema-data-export");
      expect(exported.formatVersion).toBe(1);
      expect(exported.count).toBe(total - 1);
      expect(exported.records).toHaveLength(exported.count);
      expect(exported.piiFieldsOmitted).toEqual(["phone"]);

      const ids = exported.records.map((r) => r.ItemId as string);
      expect(ids).not.toContain(deletedId);
      expect(new Set(ids).size).toBe(ids.length);
      for (let i = 1; i < ids.length; i++) {
        expect(ids[i - 1] < ids[i], `ItemIds ascending at ${i}`).toBe(true);
      }
      for (const record of exported.records) {
        expect(record).not.toHaveProperty("phone");
        expect(record).toHaveProperty("name");
        expect(String(record.when)).toMatch(/Z$/);
      }
    });

    await test.step("Step 5: unknown schema -> 404 SCHEMA_NOT_FOUND; blank -> 400 SCHEMA_NAME_REQUIRED (C2, C3)", async () => {
      const unknown = await exportData(`DoesNotExist${runId}`);
      expect(unknown.status).toBe(404);
      expect(unknown.body.message).toBe("SCHEMA_NOT_FOUND");

      const blank = await exportData("");
      expect(blank.status).toBe(400);
      expect(blank.body.message).toBe("SCHEMA_NAME_REQUIRED");
    });
  });
});
