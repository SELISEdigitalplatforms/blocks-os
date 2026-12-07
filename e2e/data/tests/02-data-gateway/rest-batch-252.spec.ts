import { expect, type APIResponse, type Locator } from "@playwright/test";
import { test } from "../../support/test-base";
import { openEnvironment } from "../../support/navigation";
import { resolveDataProjectId } from "../../support/open-data-gateway";
import {
  addStringField,
  createSchema,
  deleteSchemas,
  publishPendingSchemas,
  toasts,
} from "../../support/schema-helpers";
import { createProject, deleteCreatedProject } from "../../support/create-and-delete-project";
import { waitVisible } from "../../support/wait-visible";
import { PlaygroundPage } from "../../pages/PlaygroundPage";
import { DataGatewayConfigurationPage } from "../../pages/DataGatewayConfigurationPage";

/**
 * #252 (Data gateway: REST batch requests with all-or-nothing transactions) §10 steps 1-9.
 *
 * One test with a `test.step` per §10 step, so the probe result (step 2), the replayed headers
 * (step 1) and the ids flow between steps, and `afterEach` deletes the two schemas as §10 says.
 * Steps 3-5 need a replica set: while dev is standalone (step 2 answers 501) they are skipped with
 * `step.skip` (the step-level form of `test.skip`), so steps 6-9 still run; `test.skip` would end
 * the whole test there.
 */

const ts = Date.now();
const schemaA = `E2eBatchA_${ts}`;
const schemaB = `E2eBatchB_${ts}`;
const createdSchemas: string[] = [];

const ATOMIC_NOT_SUPPORTED_MESSAGE =
  "all-or-nothing needs a replica set; send atomic: false, or run your MongoDB as a replica set";
const STANDALONE_NOTE = "dev is standalone; DevOps gate pending";
const ANALYTICS_GATE_NOTE =
  "analytics access unavailable for the shared project; Graph Log not checked";

type BatchResult = {
  index: number;
  id?: string;
  status: "OK" | "FAILED" | "DEPENDENCY_FAILED" | "NOT_RUN" | "ROLLED_BACK";
  itemId?: string;
  itemIds?: string[];
  created?: boolean;
  totalImpactedData?: number;
  httpStatus?: number;
  errorCode?: string;
  message?: string;
};

type BatchBody = {
  success: boolean;
  atomic: boolean;
  errorCode?: string;
  message?: string;
  fieldErrors?: { field: string; message: string; validationType: string }[];
  failedOperation?: { index: number; id?: string };
  traceId?: string;
  results?: BatchResult[];
};

type Operation = Record<string, unknown>;

test.describe("feature: REST batch requests (#252)", () => {
  // Two schemas (three fields), a publish, a throwaway project created and deleted on Blocks OS and
  // a Graph Log wait of up to 90 s: longer than the single-schema specs' 600 s.
  test.setTimeout(900_000);

  test.afterEach(async ({ page }) => {
    // B first: its Ref values point at A's records.
    await deleteSchemas(page, createdSchemas.splice(0).reverse());
  });

  test("batch template, atomic and non-atomic batches, pre-checks, Graph Log and availability (#252 §10 steps 1-9)", async ({
    page,
  }) => {
    await openEnvironment(page);
    await page.setViewportSize({ width: 1440, height: 900 });

    let origin = "";
    let headers: Record<string, string> = {};
    let standalone = false;
    let committedBatchSeen = false;

    const gateway = () => `${origin}/api/data/gateway`;

    const batch = async (
      operations: Operation[],
      options: { atomic?: boolean; stopOnError?: boolean } = {},
    ): Promise<{ status: number; body: BatchBody }> => {
      const response = await page.request.post(`${origin}/api/data/gateway:batch`, {
        headers,
        data: { ...options, operations },
        failOnStatusCode: false,
      });
      return { status: response.status(), body: (await response.json()) as BatchBody };
    };

    const getItem = (schema: string, itemId: string): Promise<APIResponse> =>
      page.request.get(`${gateway()}/${schema}/${encodeURIComponent(itemId)}`, {
        headers,
        failOnStatusCode: false,
      });

    /** Number of A records whose Name equals `name` (single-route list with a filter). */
    const countA = async (name: string): Promise<number> => {
      const response = await page.request.post(`${gateway()}/${schemaA}:query`, {
        headers,
        data: { where: { Name: { eq: name } }, paging: { pageNo: 1, pageSize: 10 } },
        failOnStatusCode: false,
      });
      expect(response.status(), `list ${schemaA} where Name eq ${name}`).toBe(200);
      return ((await response.json()) as { items: unknown[] }).items.length;
    };

    const statuses = (body: BatchBody) => (body.results ?? []).map((r) => r.status);

    await test.step("Setup: publish E2eBatchA_<ts> (Name) and E2eBatchB_<ts> (Name, Ref)", async () => {
      await createSchema(page, schemaA);
      createdSchemas.push(schemaA);
      await addStringField(page, "Name");
      await createSchema(page, schemaB);
      createdSchemas.push(schemaB);
      await addStringField(page, "Name");
      await addStringField(page, "Ref");
      await publishPendingSchemas(page, schemaB);
    });

    await test.step("Step 1: Batch template in the requests drawer, Use in builder, confirm, send (H12, H13, H14)", async () => {
      const playground = new PlaygroundPage(page);
      await playground.goto(resolveDataProjectId(page) ?? undefined);

      await page.getByRole("button", { name: "Requests", exact: true }).click();
      const drawer = page
        .getByRole("dialog")
        .filter({ has: page.getByRole("heading", { name: "Requests", exact: true }) });
      await expect(drawer).toBeVisible({ timeout: 15_000 });
      await drawer.getByRole("textbox", { name: "Search entities" }).fill(schemaA);
      const entity = drawer.getByRole("button", { name: schemaA }).first();
      await expect(entity).toBeVisible({ timeout: 30_000 });
      await entity.click();
      await expect(entity).toHaveAttribute("aria-expanded", "true");

      // H12: Batch is the last item of the entity, POST :batch, titled "Batch of operations".
      const last = drawer.getByRole("listitem").last();
      await expect(last).toContainText("POST");
      await expect(last).toContainText(":batch");
      await expect(last).toContainText("Batch of operations");
      await last.getByRole("button", { name: "Use in builder: POST :batch" }).click();
      await expect(drawer).toBeHidden({ timeout: 10_000 });

      // H12: the builder holds POST and :batch (the §6.6 body is checked on the request below).
      await expect(page.getByRole("combobox", { name: "Method" })).toHaveText("POST");
      await expect(page.getByLabel("Request path")).toHaveValue(":batch");

      // H14: the body holds an update, so the bulk-update confirm asks before sending.
      await page.getByRole("button", { name: "Send", exact: true }).click();
      const confirm = page
        .getByRole("dialog")
        .filter({ has: page.getByRole("heading", { name: "Update every matching record?" }) });
      await expect(confirm).toBeVisible({ timeout: 10_000 });
      const sent = page.waitForRequest(/\/api\/data\/gateway:batch$/, { timeout: 30_000 });
      await confirm.getByRole("button", { name: "Update records" }).click();
      const request = await sent;

      // H13: sent to ${origin}/api/data/gateway:batch with the usual headers.
      expect(request.method()).toBe("POST");
      origin = new URL(request.url()).origin;
      headers = Object.fromEntries(
        Object.entries(await request.allHeaders()).filter(
          ([key]) => key === "authorization" || key.startsWith("x-"),
        ),
      );
      expect(Object.keys(headers), "x-blocks-key on the playground's batch").toContain(
        "x-blocks-key",
      );

      // H12: the §6.6 body: an insert with id "first", then an update whose where uses first.itemId.
      const body = request.postDataJSON() as { atomic: boolean; operations: Operation[] };
      expect(body.atomic).toBe(true);
      expect(body.operations[0]).toMatchObject({ id: "first", op: "insert", schema: schemaA });
      expect(body.operations[1]).toMatchObject({
        op: "update",
        schema: schemaA,
        where: { ItemId: { eq: { $ref: "first.itemId" } } },
      });

      // H13: status shown as returned; 200 on a replica set, 501 while dev is standalone.
      const response = await request.response();
      const status = response?.status();
      expect([200, 501], "template batch status").toContain(status);
      await expect(
        page
          .locator("span:visible")
          .filter({ hasText: new RegExp(`^${status}\\b`) })
          .first(),
      ).toBeVisible({ timeout: 15_000 });
    });

    await test.step("Step 2: topology probe (C5 on standalone, H1 on a replica set)", async () => {
      const probe = `probe-${ts}`;
      const { status, body } = await batch(
        [{ op: "insert", schema: schemaA, input: { Name: probe } }],
        { atomic: true },
      );
      expect([200, 501], "probe status").toContain(status);
      standalone = status === 501;
      if (standalone) {
        // C5: refused before anything runs, exact message, nothing stored.
        expect(body.success).toBe(false);
        expect(body.errorCode).toBe("ATOMIC_NOT_SUPPORTED");
        expect(body.message).toBe(ATOMIC_NOT_SUPPORTED_MESSAGE);
        expect(body.traceId).toBeTruthy();
        expect(body.results).toBeUndefined();
        expect(await countA(probe), "C5: no probe row").toBe(0);
        test.info().annotations.push({ type: "topology", description: STANDALONE_NOTE });
      } else {
        // H1: one OK result per operation.
        expect(body.success).toBe(true);
        expect(body.atomic).toBe(true);
        expect(body.results?.[0]?.status).toBe("OK");
        expect(body.results?.[0]?.totalImpactedData).toBe(1);
        test.info().annotations.push({ type: "topology", description: "dev is a replica set" });
      }
    });

    await test.step("Step 3: atomic batch with $ref across two schemas (H1, H2)", async (step) => {
      step.skip(standalone, STANDALONE_NOTE);
      const { status, body } = await batch([
        { id: "a", op: "insert", schema: schemaA, input: { Name: `a-${ts}` } },
        {
          id: "b",
          op: "insert",
          schema: schemaB,
          input: [
            { Name: "b0", Ref: { $ref: "a.itemId" } },
            { Name: "b1", Ref: { $ref: "a.itemId" } },
          ],
        },
        {
          op: "update",
          schema: schemaA,
          where: { ItemId: { eq: { $ref: "a.itemId" } } },
          input: { Name: `a2-${ts}` },
        },
      ]);
      // H1: committed, one OK per operation in order.
      expect(status).toBe(200);
      expect(body.success).toBe(true);
      expect(body.atomic).toBe(true);
      expect(statuses(body)).toEqual(["OK", "OK", "OK"]);
      const itemId = body.results?.[0]?.itemId ?? "";
      expect(itemId).not.toBe("");
      expect(body.results?.[1]?.itemIds).toHaveLength(2);
      expect(body.results?.[1]?.totalImpactedData).toBe(2);
      expect(body.results?.[2]?.totalImpactedData).toBe(1);

      // H2: the B rows carry A's ItemId; the update found A through the same $ref.
      const b0 = await getItem(schemaB, body.results?.[1]?.itemIds?.[0] ?? "");
      expect(b0.status()).toBe(200);
      expect(((await b0.json()) as { Ref?: string }).Ref).toBe(itemId);
      const a = await getItem(schemaA, itemId);
      expect(a.status()).toBe(200);
      expect(((await a.json()) as { Name?: string }).Name).toBe(`a2-${ts}`);
      committedBatchSeen = true;
    });

    await test.step("Step 4: atomic rollback on a duplicate ItemId and on a 0-match update (C4, C18)", async (step) => {
      step.skip(standalone, STANDALONE_NOTE);
      const dup = `dup-${ts}`;
      const duplicate = await batch([
        { op: "insert", schema: schemaA, input: { ItemId: dup, Name: "d1" } },
        { op: "insert", schema: schemaA, input: { ItemId: dup, Name: "d2" } },
      ]);
      // C4: the failing op's answer, earlier op rolled back, nothing kept.
      expect(duplicate.status).toBe(409);
      expect(duplicate.body.success).toBe(false);
      expect(duplicate.body.errorCode).toBe("VALIDATION_ERROR");
      expect(duplicate.body.failedOperation?.index).toBe(1);
      expect(statuses(duplicate.body)).toEqual(["ROLLED_BACK", "FAILED"]);
      expect(duplicate.body.results?.[1]?.httpStatus).toBe(409);
      expect((await getItem(schemaA, dup)).status(), "C4: duplicate insert rolled back").toBe(404);

      const zeroMatch = await batch([
        { id: "a", op: "insert", schema: schemaA, input: { Name: `zm-${ts}` } },
        {
          id: "u",
          op: "update",
          schema: schemaA,
          where: { Name: { eq: `none-${ts}` } },
          input: { Name: "x" },
        },
      ]);
      // C18: a 0-match update fails the atomic batch with 404 NOT_FOUND and rolls the insert back.
      expect(zeroMatch.status).toBe(404);
      expect(zeroMatch.body.errorCode).toBe("NOT_FOUND");
      expect(zeroMatch.body.failedOperation).toEqual({ index: 1, id: "u" });
      expect(statuses(zeroMatch.body)).toEqual(["ROLLED_BACK", "FAILED"]);
      expect(zeroMatch.body.results?.[1]?.httpStatus).toBe(404);
      expect(await countA(`zm-${ts}`), "C18: no zm row").toBe(0);
    });

    await test.step("Step 5: upsert creates, then updates through $ref (H3)", async (step) => {
      step.skip(standalone, STANDALONE_NOTE);
      const up = `up-${ts}`;
      const { status, body } = await batch([
        { id: "u", op: "upsert", schema: schemaA, itemId: up, input: { Name: "1" } },
        { op: "upsert", schema: schemaA, itemId: { $ref: "u.itemId" }, input: { Name: "2" } },
      ]);
      expect(status).toBe(200);
      expect(statuses(body)).toEqual(["OK", "OK"]);
      expect(body.results?.[0]?.itemId).toBe(up);
      expect(body.results?.[0]?.created).toBe(true);
      expect(body.results?.[1]?.created).toBe(false);
      const item = await getItem(schemaA, up);
      expect(item.status()).toBe(200);
      expect(((await item.json()) as { Name?: string }).Name).toBe("2");
    });

    await test.step("Step 6: non-atomic batches, dependency, stopOnError and 0 matches (C8, H5, C18)", async () => {
      const dependent: Operation[] = [
        { id: "x", op: "insert", schema: schemaA, input: { ItemId: "bad id!" } },
        { op: "insert", schema: schemaB, input: { Ref: { $ref: "x.itemId" } } },
        { op: "insert", schema: schemaA, input: { Name: `ok-${ts}` } },
      ];
      // C8: 207, FAILED with its single route's 400, DEPENDENCY_FAILED (424 in the result only), OK.
      const run = await batch(dependent, { atomic: false });
      expect(run.status).toBe(207);
      expect(run.body.success).toBe(false);
      expect(run.body.atomic).toBe(false);
      expect(statuses(run.body)).toEqual(["FAILED", "DEPENDENCY_FAILED", "OK"]);
      expect(run.body.results?.[0]?.httpStatus).toBe(400);
      expect(run.body.results?.[1]?.httpStatus).toBe(424);
      expect(run.body.results?.[1]?.errorCode).toBe("DEPENDENCY_FAILED");
      expect(run.body.results?.[2]?.httpStatus).toBeUndefined();
      // H5: the OK operation is saved as its single route.
      expect(await countA(`ok-${ts}`), "H5: ok row saved once").toBe(1);

      // C8: stopOnError marks everything after the first failure NOT_RUN.
      const stopped = await batch(dependent, { atomic: false, stopOnError: true });
      expect(stopped.status).toBe(207);
      expect(statuses(stopped.body)).toEqual(["FAILED", "NOT_RUN", "NOT_RUN"]);
      expect(stopped.body.results?.[1]?.httpStatus).toBeUndefined();
      expect(await countA(`ok-${ts}`), "C8: stopOnError saved nothing more").toBe(1);

      // C18: a non-atomic 0-match delete is FAILED 404 NOT_FOUND and the rest still runs.
      const where = { Name: { eq: `none-${ts}` } };
      const zero = await batch(
        [
          { op: "delete", schema: schemaA, where },
          { op: "insert", schema: schemaA, input: { Name: `after-${ts}` } },
        ],
        { atomic: false },
      );
      expect(zero.status).toBe(207);
      expect(statuses(zero.body)).toEqual(["FAILED", "OK"]);
      expect(zero.body.results?.[0]?.httpStatus).toBe(404);
      expect(zero.body.results?.[0]?.errorCode).toBe("NOT_FOUND");
      expect(await countA(`after-${ts}`)).toBe(1);

      // C18: the single :deleteMany route keeps its 200 answer for 0 matches (R33).
      const deleteMany = await page.request.post(`${gateway()}/${schemaA}:deleteMany`, {
        headers,
        data: { where },
        failOnStatusCode: false,
      });
      expect(deleteMany.status()).toBe(200);
      expect(await deleteMany.json()).toMatchObject({ acknowledged: false, totalImpactedData: 0 });
    });

    await test.step("Step 7: pre-checks refuse before anything runs (C1, C2, C3, C11)", async () => {
      // C1: more than 100 operations.
      const tooMany = await batch(
        Array.from({ length: 101 }, (_, i) => ({
          op: "insert",
          schema: schemaA,
          input: { Name: `pc-${ts}-${i}` },
        })),
      );
      expect(tooMany.status).toBe(400);
      expect(tooMany.body.errorCode).toBe("INVALID_BATCH");
      expect(tooMany.body.results).toBeUndefined();

      // C1: op names are exact.
      const badOp = await batch([
        { op: "Insert", schema: schemaA, input: { Name: `pc-op-${ts}` } },
      ]);
      expect(badOp.status).toBe(400);
      expect(badOp.body.errorCode).toBe("INVALID_BATCH");
      expect(badOp.body.fieldErrors?.map((e) => e.field)).toContain("operations[0].op");
      expect(badOp.body.results).toBeUndefined();

      // C2: a $ref to a later operation.
      const laterRef = await batch([
        { op: "insert", schema: schemaA, input: { Name: { $ref: "later.itemId" } } },
        { id: "later", op: "insert", schema: schemaA, input: { Name: `pc-later-${ts}` } },
      ]);
      expect(laterRef.status).toBe(400);
      expect(laterRef.body.errorCode).toBe("INVALID_REF");
      expect(laterRef.body.failedOperation?.index).toBe(0);
      expect(laterRef.body.results).toBeUndefined();

      // C3: an unknown schema refuses the whole batch, the valid A insert before it included.
      const unknown = await batch([
        { op: "insert", schema: schemaA, input: { Name: `pc-nope-${ts}` } },
        { op: "insert", schema: `Nope${ts}`, input: { Name: "n" } },
      ]);
      expect(unknown.status).toBe(404);
      expect(unknown.body.errorCode).toBe("NOT_FOUND");
      expect(unknown.body.failedOperation?.index).toBe(1);
      expect(unknown.body.results).toBeUndefined();

      // C11: a wrong content type gets today's problem shape.
      const plain = await page.request.post(`${origin}/api/data/gateway:batch`, {
        headers: { ...headers, "content-type": "text/plain" },
        data: JSON.stringify({
          operations: [{ op: "insert", schema: schemaA, input: { Name: `pc-plain-${ts}` } }],
        }),
        failOnStatusCode: false,
      });
      expect(plain.status()).toBe(415);
      expect(plain.headers()["content-type"]).toContain("application/problem+json");
      expect(((await plain.json()) as { code?: string }).code).toBe("UNSUPPORTED_MEDIA_TYPE");

      // C1-C3, C11: nothing was written.
      for (const name of [
        `pc-${ts}-0`,
        `pc-${ts}-100`,
        `pc-op-${ts}`,
        `pc-later-${ts}`,
        `pc-nope-${ts}`,
        `pc-plain-${ts}`,
      ]) {
        expect(await countA(name), `no A row ${name}`).toBe(0);
      }
    });

    await test.step("Step 8: Graph Log shows Mode, Outcome and a line per operation (H7)", async (step) => {
      // Step 3's committed batch on a replica set; step 6's first batch while dev is standalone.
      const signature = committedBatchSeen
        ? { schema: schemaB, status: /\bOK\b/, outcome: /committed/i, rows: 3 }
        : {
            schema: schemaB,
            status: /\bDEPENDENCY_FAILED\b/,
            outcome: /partly completed/i,
            rows: 3,
          };

      const configuration = page
        .waitForResponse((r) => r.url().includes("/api/data/gateway-options"), { timeout: 30_000 })
        .catch(() => null);
      await page.goto(
        `${origin}/app/${resolveDataProjectId(page)}/data-gateway/analytics?tab=requests`,
        { waitUntil: "domcontentloaded" },
      );
      await configuration;
      // H7 needs the Request log. The analytics entitlement is per project (as in analytics.spec.ts):
      // where the shared project has no analytics access, skip this step with a note, so step 9 still runs.
      const requestLog = page.getByText("Request log", { exact: true });
      const analyticsGate = page.getByRole("heading", { name: "Analytics access unavailable" });
      await expect(requestLog.or(analyticsGate).first()).toBeVisible({ timeout: 30_000 });
      // The Request log renders (blurred) behind the gate, so wait for the gate itself.
      if (await waitVisible(analyticsGate, 10_000)) {
        test.info().annotations.push({ type: "analytics", description: ANALYTICS_GATE_NOTE });
        step.skip(true, ANALYTICS_GATE_NOTE);
      }
      await expect(requestLog).toBeVisible({ timeout: 30_000 });

      const sheet = page.getByRole("dialog");
      const matches = (dialog: Locator) =>
        dialog
          .getByRole("row")
          .filter({ hasText: signature.schema })
          .filter({ hasText: signature.status })
          .first();

      const applyFilters = async () => {
        const playgroundOps = page.getByRole("switch", { name: "Include Playground operations" });
        await expect(playgroundOps).toBeVisible({ timeout: 30_000 });
        if ((await playgroundOps.getAttribute("aria-checked")) !== "true") {
          await playgroundOps.click();
        }
        await expect(playgroundOps).toHaveAttribute("aria-checked", "true");
        const transport = page.getByRole("combobox", { name: "Transport" });
        await transport.click();
        await page.getByRole("option", { name: "REST", exact: true }).click();
        await expect(transport).toContainText("REST");
      };

      /** Opens batch rows (newest first, first 3 pages) until the sheet shows the signature. */
      const openEntry = async (): Promise<boolean> => {
        for (let pageNo = 0; pageNo < 3; pageNo++) {
          const rows = page
            .locator("table tbody tr.cursor-pointer")
            .filter({ has: page.getByRole("cell", { name: "batch", exact: true }) });
          if (!(await waitVisible(rows.first(), 15_000))) return false;
          const count = await rows.count();
          for (let i = 0; i < count; i++) {
            await rows.nth(i).click();
            await expect(sheet).toBeVisible({ timeout: 10_000 });
            if (await waitVisible(matches(sheet), 2_000)) return true;
            await sheet.getByRole("button", { name: "Close details" }).click();
            await expect(sheet).toBeHidden({ timeout: 10_000 });
          }
          const next = page.getByRole("button", { name: "Next page" });
          if (!(await waitVisible(next, 1_000)) || (await next.isDisabled())) return false;
          await next.click();
        }
        return false;
      };

      // §10: reload for up to 90 s until the entry is logged.
      await expect(async () => {
        if (await sheet.isVisible()) await page.keyboard.press("Escape");
        await page.reload({ waitUntil: "domcontentloaded" });
        await expect(requestLog).toBeVisible({ timeout: 30_000 });
        await applyFilters();
        expect(await openEntry(), "batch entry in the Graph Log").toBe(true);
      }).toPass({ timeout: 90_000 });

      // H7: Mode, Outcome and the lines table with one row per operation.
      await expect(sheet.getByText("Mode", { exact: true })).toBeVisible();
      await expect(sheet.getByText("Outcome", { exact: true })).toBeVisible();
      await expect(sheet).toContainText(signature.outcome);
      for (const header of ["#", "Id", "Schema", "Operation", "Status", "Rows"]) {
        await expect(sheet.getByRole("columnheader", { name: header, exact: true })).toBeVisible();
      }
      await expect(sheet.locator("tbody tr")).toHaveCount(signature.rows);
      await expect(
        sheet
          .getByRole("row")
          .filter({ hasText: schemaA })
          .filter({ hasText: /\binsert\b/ })
          .filter({ hasText: /\bOK\b/ })
          .first(),
      ).toBeVisible();
      await test.info().attach("graph-log-batch-1440x900-light", {
        body: await page.screenshot(),
        contentType: "image/png",
      });
      await sheet.getByRole("button", { name: "Close details" }).click();
    });

    await test.step("Step 9: atomic-batch availability (H10, H11, C12)", async () => {
      // H10: the shared project's source answers from its topology (step 2).
      const availability = await page.request.get(
        `${origin}/api/DataGateway/GetAtomicBatchAvailability`,
        { headers, failOnStatusCode: false },
      );
      expect(availability.status()).toBe(200);
      expect(((await availability.json()) as { availability?: string }).availability).toBe(
        standalone ? "not_available" : "available",
      );

      let projectName: string | undefined;
      try {
        projectName = (await createProject(page)).projectName;
        const configurationPage = new DataGatewayConfigurationPage(page);
        await configurationPage.goto();
        await configurationPage.waitForLoaded();

        await page.getByRole("radio", { name: /My data sources/ }).click();
        await page
          .getByRole("textbox", { name: "Connection String" })
          .fill("mongodb://blocks-e2e-unreachable.invalid:27017/?serverSelectionTimeoutMS=2000");
        await page.getByRole("textbox", { name: "Database Name" }).fill("e2e");
        await page.getByRole("button", { name: "Save Changes" }).click();
        const confirm = page.getByRole("dialog").filter({
          has: page.getByRole("heading", { name: /Confirm data source (configuration|update)\?/ }),
        });
        await expect(confirm).toBeVisible({ timeout: 15_000 });
        await confirm.getByRole("button", { name: "Confirm", exact: true }).click();

        // C12: the save result is unchanged (success toast), then H11: one result text.
        await expect(
          toasts(page).filter({ hasText: /Configuration (created|updated) successfully/ }),
        ).toBeVisible({ timeout: 30_000 });
        const line = page
          .getByRole("status")
          .filter({ hasText: "All-or-nothing batches: unknown (could not connect)" });
        await expect(line).toBeVisible({ timeout: 60_000 });
        await expect(line).toHaveAttribute("aria-live", "polite");
        await test.info().attach("availability-unknown-1440x900-light", {
          body: await page.screenshot(),
          contentType: "image/png",
        });
      } finally {
        if (projectName) await deleteCreatedProject(page, projectName);
        // Back on the shared project, so afterEach deletes the schemas there.
        await openEnvironment(page).catch(() => undefined);
      }
    });
  });
});
