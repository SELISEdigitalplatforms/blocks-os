import { randomUUID } from "crypto";
import type { APIResponse, BrowserContext, Page } from "@playwright/test";
import { expect, test } from "../../support/test-base";
import { openEnvironment } from "../../support/navigation";
import { deleteSchemas, publishPendingSchemas } from "../../support/schema-helpers";
import { signedInConsoleApi, type ConsoleApi } from "../../support/console-api";
import {
  dataImportPayloads,
  deleteStorageFile,
  installDataImportCapture,
  readStorageFile,
  uploadImportFile,
  waitForDataImportPayload,
  type DataImportPayload,
} from "../../support/data-import-api";

/**
 * Story #362 (Data Gateway JSON import), server phase (ticket #385): spec §10 steps 1-9 against
 * `POST /api/data/schema-exchange/import-data` and the `data-import` notification.
 *
 * One test per §10 step in a serial group. The steps share one browser page, opened in `beforeAll`, because the
 * notification capture (an init script recording `data-import` window events, as schema-import-api.spec.ts) lives
 * in that page and is cleared by a navigation; the import calls go through the console helper (the impersonated
 * console session, the only caller the endpoint accepts, D25), so the page never navigates after setup.
 *
 * Fixture deviation: the schema is created with the console's `POST /api/data/schemas/define` call (Name String
 * required on insert and unique, Price Int) instead of the import dialog data-tab-record-actions.spec.ts uses: a
 * legacy schema file cannot carry RequiredOn. It is then published with the suite's publish helper, and the
 * gateway is polled until it serves the schema (column-custom-no-rule-253.spec.ts).
 *
 * Prerequisite (DevOps): the root `notification-config:data-import` row (§6.5). Without it every step that waits
 * for the notification fails with the BLOCKED message of support/data-import-api.ts.
 */

const ts = Date.now();
const schema = `E2eImp362_${ts}`;
const marker = `E2E-SECRET-${ts}`;
const supplied = `e2e-${ts}`;
const IMPORT_DATA = "/api/data/schema-exchange/import-data";
const gateway = `/api/data/gateway/${schema}`;

type ServiceResponse = {
  isSuccess?: boolean;
  httpStatusCode?: number;
  message?: string | null;
  errors?: Array<{ propertyName?: string; errorMessage?: string }> | null;
  data?: {
    acknowledged?: boolean;
    itemId?: string | null;
    totalImpactedData?: number;
    message?: string | null;
  } | null;
};

let context: BrowserContext | undefined;
let page: Page;
let api: ConsoleApi;
const uploadedFiles: string[] = [];
const timings: Record<string, number> = {};
let step1FileId = "";

/** Uploads `records` as a JSON file named after `label` and keeps its id for cleanup. */
async function upload(label: string, records: unknown): Promise<string> {
  const fileId = await uploadImportFile(
    api,
    page.request,
    `e2e-imp362-${ts}-${label}.json`,
    JSON.stringify(records),
  );
  uploadedFiles.push(fileId);
  return fileId;
}

/** Calls import-data with the console session and returns status, body and the response time. */
async function importData(body: Record<string, unknown>) {
  const started = Date.now();
  const response: APIResponse = await api.post(IMPORT_DATA, body);
  const elapsedMs = Date.now() - started;
  const json = (await response.json().catch(() => ({}))) as ServiceResponse;
  return { status: response.status(), body: json, elapsedMs };
}

/** Starts an import of `fileId` that must be queued (200, `data.itemId` = the file id) and waits for its payload. */
async function importAndWait(fileId: string, timingKey?: string): Promise<DataImportPayload> {
  const correlationId = randomUUID();
  const { status, body, elapsedMs } = await importData({
    schemaName: schema,
    fileId,
    messageCoRelationId: correlationId,
  });
  if (timingKey) {
    timings[timingKey] = elapsedMs;
    test.info().annotations.push({
      type: "response-time",
      description: `${timingKey}: import-data answered in ${elapsedMs} ms`,
    });
  }
  expect(status, `import-data status (message ${String(body.message)})`).toBe(200);
  expect(body.isSuccess).toBe(true);
  expect(body.data?.acknowledged).toBe(true);
  expect(body.data?.itemId).toBe(fileId);
  const payload = await waitForDataImportPayload(page, correlationId);
  expect(payload.SchemaName).toBe(schema);
  expect(payload.FileId).toBe(fileId);
  return payload;
}

/** Every live record of the schema (console read: rules do not apply). */
async function listRecords(): Promise<Array<{ ItemId: string; Name?: string }>> {
  const response = await api.get(`${gateway}?pageNo=1&pageSize=100`);
  expect(response.status(), `list ${schema}`).toBe(200);
  return (
    ((await response.json()) as { items?: Array<{ ItemId: string; Name?: string }> }).items ?? []
  );
}

/** Record numbers ascending (null last), no "Item n" prefix and no `[i].` path in any message. */
function expectErrorShape(payload: DataImportPayload) {
  const errors = payload.Errors ?? [];
  const records = errors.map((error) => error.Record ?? Number.MAX_SAFE_INTEGER);
  expect(records, "Errors ordered by Record").toEqual([...records].sort((a, b) => a - b));
  for (const error of errors) {
    if (error.Record !== null) expect(error.Record).toBeGreaterThanOrEqual(1);
    expect(error.Message, "no Item prefix").not.toMatch(/^\s*Item\b/i);
    expect(error.Message, "no index path").not.toMatch(/\[\d+\]\./);
    expect(error.Message.length).toBeLessThanOrEqual(300);
  }
}

test.describe.serial("feature: Data Gateway JSON import API (#362, ticket #385)", () => {
  test.setTimeout(300_000);

  test.beforeAll(async ({ browser }, testInfo) => {
    // Schema define, a publish through the UI and up to 120 s for the gateway to serve the schema.
    testInfo.setTimeout(600_000);
    const use = testInfo.project.use;
    context = await browser.newContext({
      baseURL: use.baseURL,
      storageState: use.storageState,
      viewport: { width: 1440, height: 900 },
      ignoreHTTPSErrors: true,
    });
    page = await context.newPage();
    await installDataImportCapture(page);
    await openEnvironment(page);
    api = await signedInConsoleApi(page);

    const defined = await api.post("/api/data/schemas/define", {
      schemaName: schema,
      collectionName: schema,
      schemaType: 1,
      fields: [
        { name: "Name", type: "String", isUniqueData: true, requiredOn: "Insert" },
        { name: "Price", type: "Int" },
      ],
    });
    expect(defined.status(), `define ${schema}`).toBe(200);
    expect(((await defined.json()) as ServiceResponse).isSuccess).toBe(true);

    await publishPendingSchemas(page, schema);
    await expect
      .poll(async () => (await api.get(`${gateway}?pageNo=1&pageSize=1`)).status(), {
        timeout: 120_000,
        intervals: [2_000, 5_000],
        message: `the gateway serves ${schema}`,
      })
      .toBe(200);
  });

  test.afterAll(async () => {
    test.setTimeout(300_000);
    const note = (description: string) =>
      test.info().annotations.push({ type: "cleanup", description });
    if (api) {
      try {
        const ids = (await listRecords()).map((record) => record.ItemId);
        if (ids.length > 0) {
          const deleted = await api.post(`${gateway}:deleteMany?hardDelete=true`, {
            where: { ItemId: { in: ids } },
          });
          if (!deleted.ok()) note(`records of ${schema}: deleteMany HTTP ${deleted.status()}`);
        }
      } catch (error) {
        note(`records of ${schema}: ${String(error)}`);
      }
      for (const fileId of uploadedFiles.splice(0)) {
        try {
          await deleteStorageFile(api, fileId);
        } catch (error) {
          note(`file ${fileId}: ${String(error)}`);
        }
      }
    }
    if (page) await deleteSchemas(page, [schema]);
    await context?.close();
  });

  test("step 1: imports a valid file (H1, H3, H7, H8, H13)", async () => {
    const fileId = await upload("step1", [
      { Name: `A_${ts}`, Price: 1 },
      { Name: `B_${ts}`, Price: 2 },
    ]);
    step1FileId = fileId;
    const payload = await importAndWait(fileId, "step 1");
    expect(payload.IsSuccess).toBe(true);
    expect(payload.ImportedCount).toBe(2);
    expect(payload.ErrorCode ?? null).toBeNull();
    expect(payload.TotalErrorCount).toBe(0);
    expect(payload.Errors).toEqual([]);
    expect(payload.title).toBe("Data import finished");
    expect(payload.description).toBe(`2 records imported into ${schema}.`);

    const names = (await listRecords()).map((record) => record.Name);
    expect(names).toEqual(expect.arrayContaining([`A_${ts}`, `B_${ts}`]));
    expect((await readStorageFile(api, fileId)).listed, "the file stays in Storage (H7)").toBe(
      true,
    );
  });

  test("step 2: reports every record error and writes nothing (H9, H10, C1)", async () => {
    const before = (await listRecords()).length;
    const fileId = await upload("step2", [
      { Name: `D_${ts}`, Price: 1 },
      { Nmae: `E_${ts}` },
      { Name: `F_${ts}`, Price: "x" },
      { Name: `D_${ts}`, Price: 4 },
    ]);
    const payload = await importAndWait(fileId);
    expect(payload.IsSuccess).toBe(false);
    expect(payload.ErrorCode).toBe("VALIDATION_FAILED");
    expect(payload.ImportedCount).toBe(0);
    expect(payload.title).toBe("Data import failed");
    expect(payload.description).toBe(`Nothing was imported into ${schema}.`);
    const errors = payload.Errors ?? [];
    expect(payload.TotalErrorCount, "TotalErrorCount equals the errors listed").toBe(errors.length);
    expect(errors).toContainEqual(
      expect.objectContaining({ Record: 2, Field: "Nmae", ValidationType: "UnknownField" }),
    );
    expect(errors).toContainEqual(
      expect.objectContaining({ Record: 3, Field: "Price", ValidationType: "InvalidValue" }),
    );
    expect(errors).toContainEqual(
      expect.objectContaining({ Record: 4, Field: "Name", ValidationType: "Unique" }),
    );
    expect(errors.every((error) => error.Record !== null && error.Record <= 4)).toBe(true);
    expect(errors.map((error) => error.Record)).not.toContain(0);
    expectErrorShape(payload);
    test.info().annotations.push({
      type: "step 2 errors",
      description: errors
        .map((e) => `${e.Record}/${e.Field}/${e.ValidationType}: ${e.Message}`)
        .join(" | "),
    });
    expect((await listRecords()).length, "record count unchanged (C1)").toBe(before);
  });

  test("step 3: 60 invalid records report 60 errors and list the first 50 (C13)", async () => {
    const fileId = await upload(
      "step3",
      Array.from({ length: 60 }, (_, i) => ({ Name: `I${i}_${ts}`, Price: "x" })),
    );
    const payload = await importAndWait(fileId, "step 3");
    expect(payload.IsSuccess).toBe(false);
    expect(payload.ErrorCode).toBe("VALIDATION_FAILED");
    expect(payload.ImportedCount).toBe(0);
    expect(payload.TotalErrorCount).toBe(60);
    const errors = payload.Errors ?? [];
    expect(errors).toHaveLength(50);
    expect(errors.map((error) => error.Record)).toEqual(
      Array.from({ length: 50 }, (_, i) => i + 1),
    );
    for (const error of errors) expect(error.Field).toBe("Price");
    expectErrorShape(payload);
  });

  test("step 4: no payload property contains a submitted value (C12)", async () => {
    const fileId = await upload("step4", [
      { Name: `G_${ts}`, Price: marker },
      { Name: `H_${ts}`, Unknown362: marker },
    ]);
    const payload = await importAndWait(fileId);
    expect(payload.IsSuccess).toBe(false);
    expect(payload.ErrorCode).toBe("VALIDATION_FAILED");
    expect(payload.TotalErrorCount ?? 0).toBeGreaterThan(0);
    expect(JSON.stringify(payload), "the marker appears nowhere in the payload").not.toContain(
      marker,
    );
  });

  test("step 5: refuses a bad body, an unknown schema and an unknown file before queueing (C6, C9)", async () => {
    expect(step1FileId, "step 1 file id").not.toBe("");
    const seen = (await dataImportPayloads(page)).length;
    const correlationIds: string[] = [];

    const missing = await importData({ schemaName: schema, fileId: step1FileId });
    expect(missing.status, "missing messageCoRelationId").toBe(400);
    expect(missing.body.message).toBe("INVALID_REQUEST");
    expect(
      (missing.body.errors ?? []).map((error) => (error.propertyName ?? "").toLowerCase()),
    ).toContain("messagecorelationid");

    const unknownSchemaId = randomUUID();
    correlationIds.push(unknownSchemaId);
    const unknownSchema = await importData({
      schemaName: `E2eImp362Missing_${ts}`,
      fileId: step1FileId,
      messageCoRelationId: unknownSchemaId,
    });
    expect(unknownSchema.status, "unknown schema").toBe(404);
    expect(unknownSchema.body.message).toBe("SCHEMA_NOT_LIVE");

    const unknownFileId = randomUUID();
    correlationIds.push(unknownFileId);
    const unknownFile = await importData({
      schemaName: schema,
      fileId: randomUUID(),
      messageCoRelationId: unknownFileId,
    });
    expect(unknownFile.status, "random file id").toBe(404);
    expect(unknownFile.body.message).toBe("FILE_NOT_FOUND");

    // Nothing was queued: no data-import notification arrives within 15 s.
    await page.waitForTimeout(15_000);
    const payloads = await dataImportPayloads(page);
    expect(payloads.length, "no new data-import notification").toBe(seen);
    for (const id of correlationIds) {
      expect(payloads.some((payload) => payload?.CorrelationId === id)).toBe(false);
    }
  });

  test("step 6: refuses a caller with only x-blocks-key and no cookies (C4)", async ({
    playwright,
  }) => {
    const anonymous = await playwright.request.newContext({
      baseURL: api.origin,
      storageState: { cookies: [], origins: [] },
      // Only the key: no Origin/Referer, no session cookie, no authorization header.
      extraHTTPHeaders: { "x-blocks-key": api.blocksKey },
      ignoreHTTPSErrors: true,
    });
    try {
      const response = await anonymous.post(IMPORT_DATA, {
        data: { schemaName: schema, fileId: step1FileId, messageCoRelationId: randomUUID() },
        failOnStatusCode: false,
      });
      expect(response.status()).toBe(401);
      const body = (await response.json().catch(() => ({}))) as ServiceResponse;
      expect(body.message).toBe("AUTH_NOT_AUTHENTICATED");
    } finally {
      await anonymous.dispose();
    }
  });

  test("step 7: a supplied ItemId imports once, the second import names record 1 (H4, C10)", async () => {
    const records = [{ ItemId: supplied, Name: `C_${ts}` }];
    const first = await importAndWait(await upload("step7a", records));
    expect(first.IsSuccess).toBe(true);
    expect(first.ImportedCount).toBe(1);

    const second = await importAndWait(await upload("step7b", records));
    expect(second.IsSuccess).toBe(false);
    expect(second.ErrorCode).toBe("VALIDATION_FAILED");
    expect(second.ImportedCount).toBe(0);
    expect(second.Errors ?? []).toContainEqual(
      expect.objectContaining({ Record: 1, Field: "ItemId", ValidationType: "Unique" }),
    );
    const stored = (await listRecords()).filter((record) => record.ItemId === supplied);
    expect(stored, "one record with the supplied ItemId").toHaveLength(1);
  });

  test("step 8: no-transactions refusal (C2)", async () => {
    // Dev's MongoDB is a replica set; the 501 ATOMIC_NOT_SUPPORTED path is proven by the standalone
    // EphemeralMongoServer integration test (spec §12).
    test.skip(true, "D26: dev is a replica set");
  });

  test("step 9: records the endpoint's response times for steps 1 and 3 (informational, D24)", async () => {
    for (const key of ["step 1", "step 3"]) {
      test.info().annotations.push({
        type: "response-time",
        description:
          key in timings
            ? `${key}: import-data answered in ${timings[key]} ms`
            : `${key}: not measured`,
      });
    }
    expect(Object.keys(timings).length, "response times recorded").toBeGreaterThan(0);
  });
});
