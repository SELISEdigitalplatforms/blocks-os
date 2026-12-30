import fs from "fs";
import path from "path";
import type { BrowserContext, Page, Request, Route } from "@playwright/test";
import { expect, test } from "../../support/test-base";
import { openEnvironment } from "../../support/navigation";
import { selectSchema } from "../../support/open-data-gateway";
import {
  addStringField,
  deleteSchemas,
  publishPendingSchemas,
  toasts,
} from "../../support/schema-helpers";
import { signedInConsoleApi, type ConsoleApi } from "../../support/console-api";
import { DATA_IMPORT_BLOCKED, deleteStorageFile } from "../../support/data-import-api";
import { DataTabRecordActions } from "../../components/DataTabRecordActions";
import { DataImportModal } from "../../components/DataImportModal";

/**
 * Story #362 (Data Gateway JSON import), console phase (ticket #386): spec §10 steps 1-15 on the
 * Data tab's "Import data" modal, run on dev after both phases are merged and deployed.
 *
 * The steps share one browser page in a serial group (as data-import-api-362.spec.ts): the Data
 * tab's import state lives in that page. Fixtures are created with the console's
 * `POST /api/data/schemas/define` call (#385's fixture deviation: a legacy schema file cannot carry
 * RequiredOn), the Reference rule with `POST /api/data/data-validations`, then published with the
 * suite's publish helper.
 *
 * Prerequisite (DevOps): the root `notification-config:data-import` row (SPEC1 §6.5). Without it
 * the steps that wait for a result fail with DATA_IMPORT_BLOCKED (blocked, not skipped).
 * Step 6 needs the `test` project's Default storage configuration at its 5 MB default; it is
 * skipped with the reason when it differs. Step 12 is skipped by decision D26.
 */

const ts = Date.now();
const schema = `E2eImpUi362_${ts}`;
const refSchema = `E2eImpUi362Ref_${ts}`;
const draftSchema = `E2eImpUi362NotLive_${ts}`;
const draftField = `Draft${ts}`;
const gateway = `/api/data/gateway/${schema}`;
const PRESIGN = "/files/get-pre-signed-url-for-upload";
/** The console reads the storage configurations from os (`api.os` + `/Storage/Gets`). */
const STORAGE_CONFIGS = "/Storage/Gets";
const IMPORT_DATA = "/schema-exchange/import-data";
const MAX_IMPORT_BYTES = 10_485_760;
const DEFAULT_STORAGE_BYTES = 5_242_880;

type Presign = { body: Record<string, unknown>; at: number };

let context: BrowserContext | undefined;
let page: Page;
let api: ConsoleApi;
let ui: DataTabRecordActions;
let modal: DataImportModal;
let outDir = "";
let samplePath = "";
const presigns: Presign[] = [];
const uploadedFiles = new Set<string>();

const pathOf = (request: Request) => new URL(request.url()).pathname;

/** Writes `content` to a file of this run and returns its path. */
function writeFile(name: string, content: string | Buffer): string {
  const filePath = path.join(outDir, name);
  fs.writeFileSync(filePath, content);
  return filePath;
}

/** A JSON array of `count` records of exactly `bytes` bytes (the last record's padding fills it). */
function sizedRecords(
  count: number,
  bytes: number,
  record: (i: number) => Record<string, unknown>,
): string {
  const records = Array.from({ length: count }, (_, i) => record(i));
  const base = JSON.stringify(records);
  const padding = bytes - base.length - `,"Pad":""`.length;
  expect(padding, "room for the padding").toBeGreaterThanOrEqual(0);
  records[count - 1] = { ...records[count - 1], Pad: "x".repeat(padding) };
  const text = JSON.stringify(records);
  expect(Buffer.byteLength(text)).toBe(bytes);
  return text;
}

/** Every request the page sends while `action` runs, by pathname. */
async function requestsDuring(action: () => Promise<void>): Promise<string[]> {
  const seen: string[] = [];
  const listener = (request: Request) => seen.push(pathOf(request));
  page.on("request", listener);
  try {
    await action();
  } finally {
    page.off("request", listener);
  }
  return seen;
}

async function listRecords(): Promise<Array<{ ItemId: string; Name?: string }>> {
  const response = await api.get(`${gateway}?pageNo=1&pageSize=200`);
  expect(response.status(), `list ${schema}`).toBe(200);
  return (
    ((await response.json()) as { items?: Array<{ ItemId: string; Name?: string }> }).items ?? []
  );
}

async function openDataTab(name = schema): Promise<void> {
  expect(await selectSchema(page, name)).toBe(true);
  await ui.openDataTab();
}

/** Waits for the success toast of an import; a missing result is the DevOps prerequisite. */
async function expectSuccessToast(count: number): Promise<void> {
  const noun = count === 1 ? "1 record" : `${count} records`;
  await expect(
    toasts(page).filter({ hasText: `${noun} imported successfully.` }),
    DATA_IMPORT_BLOCKED,
  ).toBeVisible({ timeout: 60_000 });
}

/** No "Save changes?" dialog of the schema structure form (C18). */
async function expectNoSaveDialog(): Promise<void> {
  await expect(page.getByRole("heading", { name: "Save changes?" })).toBeHidden();
}

async function screenshot(name: string): Promise<void> {
  await page.screenshot({ path: path.join(outDir, `${name}.png`) });
}

async function setTheme(dark: boolean): Promise<void> {
  await page.emulateMedia({ colorScheme: dark ? "dark" : "light" });
  await page.evaluate((isDark) => document.documentElement.classList.toggle("dark", isDark), dark);
}

async function define(name: string, fields: Array<Record<string, unknown>>): Promise<string> {
  const defined = await api.post("/api/data/schemas/define", {
    schemaName: name,
    collectionName: name,
    schemaType: 1,
    fields,
  });
  expect(defined.status(), `define ${name}`).toBe(200);
  const body = (await defined.json()) as { isSuccess?: boolean; data?: { itemId?: string } | null };
  expect(body.isSuccess, `define ${name}`).toBe(true);
  return body.data?.itemId ?? "";
}

test.describe.serial("feature: Data Gateway JSON import console (#362, ticket #386)", () => {
  test.setTimeout(300_000);

  test.beforeAll(async ({ browser }, testInfo) => {
    // Two schema defines, a Reference rule, a publish and up to 120 s for the gateway to serve the schema.
    testInfo.setTimeout(600_000);
    outDir = testInfo.outputDir;
    fs.mkdirSync(outDir, { recursive: true });
    const use = testInfo.project.use;
    context = await browser.newContext({
      baseURL: use.baseURL,
      storageState: use.storageState,
      viewport: { width: 1440, height: 900 },
      ignoreHTTPSErrors: true,
      acceptDownloads: true,
    });
    page = await context.newPage();
    ui = new DataTabRecordActions(page);
    modal = new DataImportModal(page);
    page.on("request", (request) => {
      if (!pathOf(request).endsWith(PRESIGN) || request.method() !== "POST") return;
      presigns.push({
        body: (request.postDataJSON() ?? {}) as Record<string, unknown>,
        at: Date.now(),
      });
    });
    page.on("response", async (response) => {
      if (!pathOf(response.request()).endsWith(PRESIGN) || !response.ok()) return;
      const body = (await response.json().catch(() => ({}))) as { fileId?: string };
      if (body.fileId) uploadedFiles.add(body.fileId);
    });
    await openEnvironment(page);
    api = await signedInConsoleApi(page);

    await define(refSchema, [{ name: "Title", type: "String" }]);
    const schemaId = await define(schema, [
      { name: "Name", type: "String", isUniqueData: true, requiredOn: "Insert" },
      { name: "Price", type: "Int" },
      { name: "Active", type: "Boolean" },
      { name: "Secret", type: "String", isPIIData: true },
      { name: "Category", type: "String" },
    ]);
    expect(schemaId, `the item id of ${schema}`).not.toBe("");
    const rule = await api.post("/api/data/data-validations", {
      projectKey: api.blocksKey,
      schemaId,
      fieldName: "Category",
      validations: [
        {
          type: 12,
          value: refSchema,
          secondaryValue: null,
          errorMessage: "",
          isActive: true,
          evaluationVersion: 2,
        },
      ],
    });
    expect(rule.ok(), `Reference rule on ${schema}.Category: HTTP ${rule.status()}`).toBe(true);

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
      for (const fileId of uploadedFiles) {
        try {
          await deleteStorageFile(api, fileId);
        } catch (error) {
          note(`file ${fileId}: ${String(error)}`);
        }
      }
    }
    if (page) await deleteSchemas(page, [schema, draftSchema, refSchema]);
    await context?.close();
  });

  test("step 1: Import data is enabled and opens the modal (H1, H2, H3)", async () => {
    await openDataTab();
    await expect(modal.toolbarButton()).toBeEnabled({ timeout: 30_000 });
    await expect(modal.toolbarButton()).toHaveAttribute("type", "button");
    await modal.open();
    await expect(modal.title(schema)).toBeVisible();
    await expect(modal.notes()).toContainText("The sample is built from the published schema.");
    await expect(modal.notes()).not.toContainText("Publish to include your latest changes.");
    await expect(modal.sampleLink()).toBeEnabled();
    await expect(modal.dropZone()).toBeVisible();
    await expect(modal.cancel()).toHaveText("Cancel");
    await expect(modal.submit()).toBeDisabled();
    await screenshot("idle-1440x900-light");
    await expectNoSaveDialog();
  });

  test("step 2: Download sample JSON gives two distinct records without a request (H4, H5)", async () => {
    let downloadPath = "";
    const requests = await requestsDuring(async () => {
      const download = page.waitForEvent("download");
      await modal.sampleLink().click();
      const file = await download;
      expect(file.suggestedFilename()).toBe(`${schema}_sample.json`);
      downloadPath = path.join(outDir, file.suggestedFilename());
      await file.saveAs(downloadPath);
    });
    expect(
      requests.filter((p) => p.startsWith("/api/")),
      "no request made by the click",
    ).toEqual([]);
    samplePath = downloadPath;
    const records = JSON.parse(fs.readFileSync(samplePath, "utf8")) as Array<
      Record<string, unknown>
    >;
    expect(records).toHaveLength(2);
    for (const record of records) {
      expect(record).not.toHaveProperty("ItemId");
      expect(record).not.toHaveProperty("Category");
      expect(record).toHaveProperty("Secret");
      expect(record.Tags).toEqual([]);
      expect(Object.keys(record).at(-1)).toBe("Tags");
    }
    for (const field of ["Name", "Price", "Active", "Secret"]) {
      expect(records[0][field], `${field} differs between the records`).not.toEqual(
        records[1][field],
      );
    }
    await expectNoSaveDialog();
  });

  test("step 3: importing the sample uploads it Private, runs and reloads the page (H6, H7, H8, C18)", async () => {
    const before = presigns.length;
    await modal.choose(samplePath, `${schema}_sample.json`);
    await modal.submit().click();
    await expect
      .poll(() => presigns.length, { message: "the presign request" })
      .toBeGreaterThan(before);
    const body = presigns[before].body;
    expect(body.accessModifier).toBe("Private");
    expect(body.moduleName).toBe(11);
    expect(body.configurationName).toBe("Default");
    expect(body.sizeInBytes).toBe(fs.statSync(samplePath).size);
    await expectSuccessToast(2);
    await expect(modal.dialog()).toBeHidden();
    await expect(ui.cell("Sample text 1")).toBeVisible({ timeout: 30_000 });
    await expect(ui.cell("Sample text 2")).toBeVisible();
    await expect(modal.toolbarButton()).toBeEnabled();
    await expectNoSaveDialog();
  });

  test("step 4: the toast's View imported file opens the file's Storage folder (H11)", async () => {
    await toasts(page).getByRole("button", { name: "View imported file" }).click();
    await expect(page).toHaveURL(/\/storage\?directoryId=/, { timeout: 30_000 });
    await expect(page.getByText(`${schema}_sample.json`).first()).toBeVisible({ timeout: 30_000 });
    await expectNoSaveDialog();
  });

  test("step 5: 60 records with a bad Price list 50 errors and +10 more, and write nothing (H9)", async () => {
    const before = (await listRecords()).length;
    const filePath = writeFile(
      "bad-price.json",
      JSON.stringify(Array.from({ length: 60 }, (_, i) => ({ Name: `I${ts}_${i}`, Price: "x" }))),
    );
    await openDataTab();
    await modal.open();
    await modal.choose(filePath, "bad-price.json");
    await modal.submit().click();
    await expect(
      toasts(page).filter({ hasText: "Import failed" }),
      DATA_IMPORT_BLOCKED,
    ).toBeVisible({
      timeout: 60_000,
    });
    await expect(toasts(page).filter({ hasText: "Import failed" })).toContainText(
      "Record 1 · Price ·",
    );
    await expect(modal.failure()).toBeVisible();
    await expect(modal.failureItems()).toHaveCount(50);
    await expect(modal.failure()).toContainText("+10 more");
    await expect(modal.failure().getByRole("button", { name: "View imported file" })).toBeVisible();
    await screenshot("failure-1440x900-light");
    expect((await listRecords()).length, "record count unchanged").toBe(before);
    await modal.close();
  });

  test("step 6: a 6 MB file is refused by the 5 MB storage default with no presign (C3)", async () => {
    const configs = await api.get(
      `/api/os${STORAGE_CONFIGS}?ProjectKey=${encodeURIComponent(api.blocksKey)}`,
    );
    const text = await configs.text();
    const limits = [
      ...text.matchAll(/"name"\s*:\s*"\s*default\s*"[^}]*?"maxFileSizeInBytes"\s*:\s*(\d+)/gi),
    ].map((match) => Number(match[1]));
    const configured = limits.find((limit) => limit > 0);
    test.skip(
      configured !== undefined && configured !== DEFAULT_STORAGE_BYTES,
      `the test project's Default storage limit is ${configured} bytes, not the 5 MB default`,
    );
    const filePath = writeFile(
      "six-mb.json",
      sizedRecords(10, 6_291_456, (i) => ({ Name: `Big${ts}_${i}` })),
    );
    await modal.open();
    const before = presigns.length;
    await modal.choose(filePath, "six-mb.json");
    await modal.submit().click();
    await expect(modal.error()).toHaveText(
      "This file is larger than your project's storage allows. Raise Maximum File Size in Storage settings or split the file.",
    );
    expect(presigns.length, "no presign request").toBe(before);
    await screenshot("storage-limit-1440x900-light");
    await modal.close();
  });

  test("step 7: [], {}, 1001 records and broken JSON are refused in the browser (C3)", async () => {
    const cases: Array<[string, string, string]> = [
      ["empty.json", "[]", "The file has no records."],
      [
        "object.json",
        "{}",
        "The file must be a JSON array of records, like the sample, or a data export of this schema.",
      ],
      [
        "too-many.json",
        JSON.stringify(Array.from({ length: 1001 }, (_, i) => ({ Name: `T${i}` }))),
        "The file has 1,001 records. At most 1,000 can be imported at once; split the file.",
      ],
      ["broken.json", '[{"Name":', "This file isn't valid JSON."],
    ];
    await modal.open();
    const before = presigns.length;
    for (const [name, content, message] of cases) {
      await modal.choose(writeFile(name, content), name);
      await modal.submit().click();
      await expect(modal.error()).toHaveText(message);
    }
    expect(presigns.length, "no presign request").toBe(before);
    await modal.close();
  });

  test("step 8: closing the modal while the import runs keeps it running and shows the result (C10, H12)", async () => {
    const filePath = writeFile(
      "three.json",
      JSON.stringify([1, 2, 3].map((i) => ({ Name: `Three${ts}_${i}`, Price: i }))),
    );
    await modal.open();
    await modal.choose(filePath, "three.json");
    await modal.submit().click();
    await expect(modal.running()).toBeVisible({ timeout: 60_000 });
    await screenshot("running-1440x900-light");
    await expect(modal.cancel()).toHaveText("Close");
    await modal.close();
    // The result can be quick on dev; the disabled state is checked only while it is still running.
    if (await modal.toolbarButton().isDisabled()) {
      expect(await modal.toolbarReason()).toBe("An import is running.");
    }
    await expectSuccessToast(3);
    await expect(ui.cell(`Three${ts}_1`)).toBeVisible({ timeout: 30_000 });
    await expect(modal.toolbarButton()).toBeEnabled();
  });

  test("step 9: another import's data-import event changes nothing while one runs (C7)", async () => {
    // The endpoint answer is routed, so the tab runs with no real job and only injected events arrive.
    let correlationId = "";
    const handler = async (route: Route) => {
      correlationId = String(
        (route.request().postDataJSON() as { messageCoRelationId?: string }).messageCoRelationId,
      );
      await route.fulfill({
        status: 200,
        contentType: "application/json",
        body: JSON.stringify({ isSuccess: true, data: { acknowledged: true, itemId: "x" } }),
      });
    };
    await page.route((url) => url.pathname.endsWith(IMPORT_DATA), handler);
    try {
      const filePath = writeFile("other-event.json", JSON.stringify([{ Name: `Other${ts}` }]));
      await modal.open();
      await modal.choose(filePath, "other-event.json");
      await modal.submit().click();
      await expect(modal.running()).toBeVisible({ timeout: 60_000 });
      expect(correlationId).not.toBe("");
      const dispatch = (payload: Record<string, unknown>) =>
        page.evaluate((detail) => {
          window.dispatchEvent(
            new CustomEvent("data-import", {
              detail: { message: { denormalizedPayload: JSON.stringify(detail) } },
            }),
          );
        }, payload);
      await dispatch({
        IsSuccess: true,
        CorrelationId: `not-${correlationId}`,
        FileId: "x",
        ImportedCount: 9,
      });
      await expect(toasts(page).filter({ hasText: "imported successfully" })).toHaveCount(0, {
        timeout: 3_000,
      });
      await expect(modal.running()).toBeVisible();
      // End the routed run with its own (injected) result.
      await dispatch({
        IsSuccess: false,
        CorrelationId: correlationId,
        FileId: "x",
        ErrorCode: "IMPORT_FAILED",
      });
      await expect(modal.failure()).toContainText("The import failed. Nothing was imported.");
      await modal.close();
    } finally {
      await page
        .unroute((url) => url.pathname.endsWith(IMPORT_DATA), handler)
        .catch(() => undefined);
    }
  });

  test("step 10: an unpublished change shows the note and stays out of the sample (H3, H4)", async () => {
    expect(await selectSchema(page, schema)).toBe(true);
    await addStringField(page, draftField);
    await openDataTab();
    await modal.open();
    await expect(modal.notes()).toContainText("Publish to include your latest changes.");
    const download = page.waitForEvent("download");
    await modal.sampleLink().click();
    const file = await download;
    const draftSample = path.join(outDir, `draft-${file.suggestedFilename()}`);
    await file.saveAs(draftSample);
    const records = JSON.parse(fs.readFileSync(draftSample, "utf8")) as Array<
      Record<string, unknown>
    >;
    expect(records[0]).not.toHaveProperty(draftField);
    await modal.close();
  });

  test("step 11: a schema that is not live has Import data disabled with the reason (C1)", async () => {
    await define(draftSchema, [{ name: "Title", type: "String" }]);
    await openDataTab(draftSchema);
    await expect(modal.toolbarButton()).toBeDisabled({ timeout: 30_000 });
    expect(await modal.toolbarReason()).not.toBe("");
    await screenshot("toolbar-disabled-1440x900-light");
  });

  test("step 12: no-transactions refusal (C6 501)", () => {
    test.skip(true, "D26: dev is a replica set");
  });

  test("step 13: screenshots at 1440x900 and 768x1024, light and dark (§4.4)", async () => {
    await openDataTab();
    const big = writeFile(
      "six-mb-shot.json",
      sizedRecords(10, 6_291_456, (i) => ({ Name: `Shot${ts}_${i}` })),
    );
    for (const viewport of [
      { width: 1440, height: 900 },
      { width: 768, height: 1024 },
    ]) {
      await page.setViewportSize(viewport);
      for (const dark of [false, true]) {
        await setTheme(dark);
        const label = `${viewport.width}x${viewport.height}-${dark ? "dark" : "light"}`;
        await modal.open();
        await screenshot(`idle-${label}`);
        await modal.choose(big, "six-mb-shot.json");
        await modal.submit().click();
        await expect(modal.error()).toBeVisible();
        await screenshot(`refusal-${label}`);
        await modal.close();
      }
    }
    await setTheme(false);
    await page.setViewportSize({ width: 1440, height: 900 });
  });

  test("step 14: P-b, Import click to presign within 1,000 ms for a 10 MB / 1000-record file (D24)", async () => {
    const filePath = writeFile(
      "ten-mb.json",
      sizedRecords(1000, MAX_IMPORT_BYTES, (i) => ({ Name: `Perf${ts}_${i}`, Price: i })),
    );
    let routedConfigs = false;
    const raiseLimit = async (route: Route) => {
      routedConfigs = true;
      const response = await route.fetch();
      const text = (await response.text()).replace(
        /("name"\s*:\s*"\s*default\s*"[^}]*?"maxFileSizeInBytes"\s*:\s*)(null|\d+)/gi,
        `$1${MAX_IMPORT_BYTES}`,
      );
      await route.fulfill({ response, body: text });
    };
    const abortPresign = (route: Route) => route.abort();
    const isConfigs = (url: URL) => url.pathname.endsWith(STORAGE_CONFIGS);
    const isPresign = (url: URL) => url.pathname.endsWith(PRESIGN);
    await page.route(isConfigs, raiseLimit);
    await page.route(isPresign, abortPresign);
    try {
      // The configurations are cached by the page's query client; a reload makes the modal read them through the route.
      await page.reload();
      await openDataTab();
      await modal.open();
      expect(routedConfigs, "the storage configurations were read through the route").toBe(true);
      const timings: number[] = [];
      for (let run = 0; run < 3; run += 1) {
        await modal.choose(filePath, "ten-mb.json");
        const before = presigns.length;
        const clicked = Date.now();
        await modal.submit().click();
        await expect.poll(() => presigns.length, { timeout: 10_000 }).toBeGreaterThan(before);
        timings.push(presigns[before].at - clicked);
        await expect(modal.error()).toBeVisible();
      }
      test.info().annotations.push({
        type: "P-b",
        description: `click to presign: ${timings.join(", ")} ms`,
      });
      for (const timing of timings) expect(timing).toBeLessThanOrEqual(1_000);
      await modal.close();
    } finally {
      await page.unroute(isConfigs, raiseLimit).catch(() => undefined);
      await page.unroute(isPresign, abortPresign).catch(() => undefined);
    }
  });

  test("step 15: P-d, the Data tab sends no import request before the modal opens (D24)", async () => {
    const requests = await requestsDuring(async () => {
      await page.reload();
      await openDataTab();
      await expect(modal.toolbarButton()).toBeEnabled({ timeout: 30_000 });
      await ui.refreshButton().click();
      await expect(ui.refreshButton()).toBeEnabled({ timeout: 30_000 });
    });
    for (const forbidden of [STORAGE_CONFIGS, PRESIGN, IMPORT_DATA]) {
      expect(
        requests.filter((p) => p.endsWith(forbidden)),
        `no ${forbidden} request`,
      ).toEqual([]);
    }
  });
});
