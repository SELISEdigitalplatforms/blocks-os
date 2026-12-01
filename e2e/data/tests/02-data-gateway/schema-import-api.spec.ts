import path from "path";
import { readFile, writeFile } from "fs/promises";
import { randomUUID } from "crypto";
import { expect, type Page } from "@playwright/test";
import { test } from "../../support/test-base";
import { openEnvironment } from "../../support/navigation";
import { e2eBaseUrl } from "../../support/env";
import { openDataGateway, selectSchema } from "../../support/open-data-gateway";
import { exportViaConsole } from "../../support/schema-exchange";
import { addStringField, createSchema, deleteSchemas } from "../../support/schema-helpers";
import { ImportSchemaModal } from "../../components/ImportSchemaModal";

/**
 * #99 (schema import preview and apply, server) §10 steps 1-7. API-level steps use page.request in
 * the suite's logged-in context against `${E2E_BASE_URL}/api/data/schema-exchange/...`, sending the
 * headers the console's own preview request carried (the data area's HTTP client adds them).
 */

const ts = Date.now();
const createdSchemas: string[] = [];

type PreviewRow = {
  schemaName: string;
  status: string;
  currentFingerprint: string | null;
  changes: Array<{ field: string; kind: string }>;
};
type ServiceResponse<T> = { isSuccess?: boolean; message?: string | null; data?: T | null };

test.describe("feature: schema import preview and apply API (#99)", () => {
  test.setTimeout(480_000);

  test.afterEach(async ({ page }) => {
    await deleteSchemas(page, createdSchemas.splice(0));
  });

  test("preview statuses, stale fingerprint 409, preview required 400, unknown file 404, apply (#99 §10 steps 1-7)", async ({
    page,
  }) => {
    // Recovers an expired suite session (fix-r5: a late test landed on /login) before the first step.
    await openEnvironment(page);
    const name = `E2eImpA_${ts}`;
    const added = `imp_added_${ts}`;
    const api = `${e2eBaseUrl()}/api/data/schema-exchange`;
    let headers: Record<string, string> = {};
    let fileId = "";
    let contentHash: string | null = null;

    // Records every schema-import notification the page receives (window event of genesis-os).
    await page.addInitScript(() => {
      const w = window as unknown as { __e2eSchemaImport: Array<{ correlationId: unknown }> };
      w.__e2eSchemaImport = [];
      window.addEventListener("schema-import", (event) => {
        const detail = (event as CustomEvent).detail as {
          message?: { denormalizedPayload?: unknown };
        };
        let payload = detail?.message?.denormalizedPayload;
        try {
          if (typeof payload === "string") payload = JSON.parse(payload);
        } catch {
          payload = null;
        }
        const id = (payload as { CorrelationId?: unknown } | null)?.CorrelationId;
        w.__e2eSchemaImport.push({ correlationId: id });
      });
    });

    const post = async <T>(endpoint: string, data: unknown) => {
      const response = await page.request.post(`${api}/${endpoint}`, { headers, data });
      const body = (await response.json().catch(() => ({}))) as ServiceResponse<T>;
      return { status: response.status(), body };
    };
    const previewRow = async () => {
      const { status, body } = await post<{ rows: PreviewRow[]; contentHash: string | null }>(
        "import/preview",
        { fileId },
      );
      expect(status, "preview status").toBe(200);
      const row = body.data?.rows.find((r) => r.schemaName === name);
      expect(row, `preview row ${name}`).toBeTruthy();
      return row as PreviewRow;
    };

    await test.step("#99 step 1: create E2eImpA (field code), export with the modal's defaults, get a fileId", async () => {
      createdSchemas.push(name);
      await createSchema(page, name);
      await addStringField(page, "code");
      await openDataGateway(page);
      const filePath = path.join(test.info().outputDir, "export.json");
      await exportViaConsole(page, filePath);

      const modal = new ImportSchemaModal(page);
      await modal.open();
      const preview = await modal.chooseAndReview(filePath);
      fileId = (preview.postDataJSON() as { fileId: string }).fileId;
      expect(fileId).toBeTruthy();
      const all = await preview.allHeaders();
      headers = Object.fromEntries(
        Object.entries(all).filter(
          ([key]) => key === "authorization" || key.startsWith("x-") || key === "content-type",
        ),
      );
      await modal.close();
    });

    let sameFingerprint: string | null = null;
    await test.step("#99 step 2: preview -> 200, row status same (H1, H3)", async () => {
      const row = await previewRow();
      expect(row.status).toBe("same");
      sameFingerprint = row.currentFingerprint;
      expect(sameFingerprint).toBeTruthy();
    });

    let changedFingerprint: string | null = null;
    await test.step("#99 step 3: add a field in the UI; preview -> changed with field:<new> removed (H1)", async () => {
      expect(await selectSchema(page, name)).toBe(true);
      await addStringField(page, added);
      const row = await previewRow();
      expect(row.status).toBe("changed");
      expect(row.changes).toContainEqual(
        expect.objectContaining({ field: `field:${added}`, kind: "removed" }),
      );
      changedFingerprint = row.currentFingerprint;
      expect(changedFingerprint).not.toBe(sameFingerprint);
      const { body } = await post<{ contentHash: string | null }>("import/preview", { fileId });
      contentHash = body.data?.contentHash ?? null;
      expect(contentHash).toBeTruthy();
    });

    await test.step("#99 step 4: apply with the step 2 fingerprint -> 409 SCHEMA_CHANGED_AFTER_PREVIEW (C2)", async () => {
      const { status, body } = await post("import", {
        fileId,
        contentHash,
        messageCoRelationId: randomUUID(),
        items: [{ schemaName: name, expectedFingerprint: sameFingerprint }],
      });
      expect(status).toBe(409);
      expect(body.message).toBe("SCHEMA_CHANGED_AFTER_PREVIEW");
    });

    await test.step("#99 step 5: apply without items -> 400 PREVIEW_REQUIRED (C1)", async () => {
      const { status, body } = await post("import", { fileId });
      expect(status).toBe(400);
      expect(body.message).toBe("PREVIEW_REQUIRED");
    });

    await test.step("#99 step 6: preview of an unknown file -> 404 FILE_NOT_FOUND (C13)", async () => {
      const { status, body } = await post("import/preview", { fileId: "does-not-exist" });
      expect(status).toBe(404);
      expect(body.message).toBe("FILE_NOT_FOUND");
    });

    await test.step("#99 step 7: apply with the step 3 fingerprint -> 200; the notification arrives and the field is gone (H8, H9)", async () => {
      const correlationId = randomUUID();
      const { status } = await post("import", {
        fileId,
        contentHash,
        messageCoRelationId: correlationId,
        items: [{ schemaName: name, expectedFingerprint: changedFingerprint }],
      });
      expect(status).toBe(200);
      await expect
        .poll(() => countNotifications(page, correlationId), {
          timeout: 90_000,
          message: "schema-import notification for this apply",
        })
        .toBe(1);
      await page.reload({ waitUntil: "domcontentloaded" });
      expect(await selectSchema(page, name)).toBe(true);
      await expect(
        page.locator("table:visible").getByTitle("code", { exact: true }).first(),
      ).toBeVisible({
        timeout: 30_000,
      });
      await expect(page.locator("table:visible").getByTitle(added, { exact: true })).toHaveCount(0);
    });

    await test.step("edited file: rename field code by hand in the export (ContentHash left as exported) -> the review shows the edit and the import applies it", async () => {
      const renamed = `code_ed_${ts}`;
      const exported = JSON.parse(
        await readFile(path.join(test.info().outputDir, "export.json"), "utf-8"),
      ) as { Schemas: Array<{ SchemaName: string; Fields: Array<{ Name: string }> }> };
      const schema = exported.Schemas.find((s) => s.SchemaName === name);
      const field = schema?.Fields.find((f) => f.Name === "code");
      expect(field, `field code of ${name} in the export`).toBeTruthy();
      field!.Name = renamed;
      const editedPath = path.join(test.info().outputDir, "export-edited.json");
      await writeFile(editedPath, JSON.stringify(exported, null, 2), "utf-8");

      await page.reload({ waitUntil: "domcontentloaded" });
      await openDataGateway(page);
      const modal = new ImportSchemaModal(page);
      await modal.open();
      const preview = await modal.chooseAndReview(editedPath);
      fileId = (preview.postDataJSON() as { fileId: string }).fileId;
      await modal.expectRowStatus(name, "Changed");
      await modal.close();

      const row = await previewRow();
      expect(row.changes).toContainEqual(expect.objectContaining({ field: `field:${renamed}`, kind: "added" }));
      expect(row.changes).toContainEqual(expect.objectContaining({ field: "field:code", kind: "removed" }));
      const { body } = await post<{ contentHash: string | null }>("import/preview", { fileId });
      const correlationId = randomUUID();
      const { status } = await post("import", {
        fileId,
        contentHash: body.data?.contentHash ?? null,
        messageCoRelationId: correlationId,
        items: [{ schemaName: name, expectedFingerprint: row.currentFingerprint }],
      });
      expect(status).toBe(200);
      await expect
        .poll(() => countNotifications(page, correlationId), {
          timeout: 90_000,
          message: "schema-import notification for the edited file's apply",
        })
        .toBe(1);
      await page.reload({ waitUntil: "domcontentloaded" });
      expect(await selectSchema(page, name)).toBe(true);
      await expect(
        page.locator("table:visible").getByTitle(renamed, { exact: true }).first(),
      ).toBeVisible({ timeout: 30_000 });
    });
    // Cleanup: the afterEach deletes E2eImpA.
  });
});

async function countNotifications(page: Page, correlationId: string): Promise<number> {
  return page.evaluate(
    (id) =>
      (
        (window as unknown as { __e2eSchemaImport?: Array<{ correlationId: unknown }> })
          .__e2eSchemaImport ?? []
      ).filter((entry) => entry.correlationId === id).length,
    correlationId,
  );
}
