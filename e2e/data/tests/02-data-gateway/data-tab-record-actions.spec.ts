import fs from "fs";
import path from "path";
import { expect, type Page, type Request, type Route } from "@playwright/test";
import { test } from "../../support/test-base";
import { openEnvironment } from "../../support/navigation";
import {
  openDataGateway,
  resolveDataProjectId,
  selectSchema,
} from "../../support/open-data-gateway";
import {
  deleteSchemas,
  legacySchemaDocument,
  publishPendingSchemas,
  writeLegacySchemaFile,
} from "../../support/schema-helpers";
import { ImportSchemaModal } from "../../components/ImportSchemaModal";
import { DataTabRecordActions } from "../../components/DataTabRecordActions";
import { PlaygroundPage } from "../../pages/PlaygroundPage";

/**
 * #55 (Data tab: edit and soft-delete a single record) §10 steps 1-10 and 12. Step 12 is extended by #162
 * (the fix spec of story #144): with introspection blocked the list query selects the access lists and
 * lists the same records; steps 12b/12c make the real gateway reject the list query (a 200 with errors).
 *
 * Open questions on #55 (not decided here, see the weekend report):
 * - Q3 (isLive null -> the published introspection decides): Edit/Delete being enabled, and step 12's
 *   "Delete enabled while the introspection is unavailable", follow the spec only when the schema's
 *   `isLive` is true. The test reads `isLive` from the schema details response and asserts those
 *   points only then; with `isLive` null they depend on Q3 and are recorded as blocked.
 * - Q2 (withItemId fallback) only differs for a projection that matches no field; step 10 projects
 *   `Title`, which exists, so it does not depend on Q2.
 * - Q4 (JSON container check, example line) concerns JSON fields; the fixture has none.
 *
 * Fixture deviation: the schema is created through the import dialog (one legacy document with all six
 * fields and their flags) instead of field-by-field in the structure editor; it is then published.
 */

const ts = Date.now();
const schema = `dg_rec_${ts}`;
const secret = `s3cr3t-${ts}`;
const createdSchemas: string[] = [];
const titles = Array.from({ length: 12 }, (_, i) => `t${String(i + 1).padStart(2, "0")}`);

type GqlBody = { data?: Record<string, unknown> | null; errors?: Array<{ message?: string }> };

const isListRequest = (r: Request) =>
  r.method() === "POST" &&
  new URL(r.url()).pathname.endsWith("/gateway") &&
  (r.postData() ?? "").includes(`get${schema}`) &&
  !(r.postData() ?? "").includes("__schema");

const isRecordRequest = (r: Request) => new URL(r.url()).pathname.includes(`/${schema}/`);

/** Records requests matching `filter` until stopped. */
function record(page: Page, filter: (r: Request) => boolean) {
  const seen: Request[] = [];
  const on = (r: Request) => {
    if (filter(r)) seen.push(r);
  };
  page.on("request", on);
  return { seen, stop: () => page.off("request", on) };
}

test.describe("feature: Data tab record edit and soft delete (#55)", () => {
  test.setTimeout(600_000);

  test.afterEach(async ({ page }) => {
    await deleteSchemas(page, createdSchemas.splice(0));
  });

  test("row menu, edit drawer, conflicts, stale record, soft delete, projection and unavailable introspection (#55 §10 steps 1-10, 12)", async ({
    page,
  }) => {
    // Recovers an expired suite session (fix-r5: a late test landed on /login) before the first step.
    await openEnvironment(page);
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.context().grantPermissions(["clipboard-read", "clipboard-write"]);
    const ui = new DataTabRecordActions(page);
    // Evidence for the Data tab's list reads (coordinator rule for #55: capture the list request and
    // response, no trace): every gateway POST outside the playground's introspection, attached at the end.
    const gatewayLog: { at: string; status: number; request: string; response: string }[] = [];
    page.on("response", (response) => {
      const request = response.request();
      if (!/\/gateway|\/api\/data\//i.test(new URL(response.url()).pathname)) return;
      const postData = request.postData() ?? "";
      if (postData.includes("__schema")) return;
      void response
        .text()
        .then((text) =>
          gatewayLog.push({
            at: new Date().toISOString(),
            status: response.status(),
            request: postData.slice(0, 600),
            response: text.slice(0, 1500),
          }),
        )
        .catch(() => undefined);
    });
    const gatewayLogPath = test.info().outputPath("gateway-list-log.json");
    page.on("close", () => fs.writeFileSync(gatewayLogPath, JSON.stringify(gatewayLog, null, 2)));
    const playground = new PlaygroundPage(page);
    let listField = "";
    let isLive: boolean | null | undefined;

    // Sends one GraphQL operation through the playground's own Execute (as data-gateway-advanced.spec.ts).
    const send = async (query: string): Promise<GqlBody> => {
      const rewrite = (route: Route) => {
        const request = route.request();
        if (request.method() !== "POST" || (request.postData() ?? "").includes("__schema")) {
          return route.fallback();
        }
        return route.continue({ postData: JSON.stringify({ query }) });
      };
      await page.route("**/gateway", rewrite);
      try {
        return (await (await playground.executeQuery()).json()) as GqlBody;
      } finally {
        await page.unroute("**/gateway", rewrite);
      }
    };

    const openDataTab = async () => {
      const details = page.waitForResponse(
        (r) => new URL(r.url()).pathname.endsWith("/schemas/get-by-id"),
        { timeout: 60_000 },
      );
      expect(await selectSchema(page, schema)).toBe(true);
      const body = (await (await details).json().catch(() => ({}))) as {
        data?: { isLive?: boolean | null };
      };
      if (body.data && "isLive" in body.data) isLive = body.data.isLive;
      await ui.openDataTab();
      // Right after seeding the tab can still read an empty list (fix-r9: "This schema has no
      // records yet." although the playground had read the 12 ItemIds): refresh until rows show.
      await expect(async () => {
        if (await page.getByText("This schema has no records yet.").isVisible()) {
          await ui.refreshButton().click();
        }
        await expect(ui.rowMenus().first()).toBeVisible({ timeout: 5_000 });
      }).toPass({ timeout: 60_000 });
    };

    await test.step("Fixture 1: create dg_rec (Title unique, Count, Active, Status enum, Secret PII, Due) and publish", async () => {
      const filePath = writeLegacySchemaFile(path.join(test.info().outputDir, `${schema}.json`), [
        {
          ...legacySchemaDocument(schema, [
            { Name: "Title", Type: "String" },
            { Name: "Count", Type: "Int" },
            { Name: "Active", Type: "Boolean" },
            { Name: "Status", Type: "Enum", EnumValues: ["Open", "Closed"] },
            { Name: "Secret", Type: "String" },
            { Name: "Due", Type: "DateTime" },
          ]),
        },
      ]);
      // Flags on the document's fields: Title unique, Secret PII.
      const docs = JSON.parse(fs.readFileSync(filePath, "utf8")) as Array<{
        Fields: Array<Record<string, unknown>>;
      }>;
      for (const field of docs[0].Fields) {
        if (field.Name === "Title") field.IsUniqueData = true;
        if (field.Name === "Secret") field.IsPIIData = true;
      }
      fs.writeFileSync(filePath, JSON.stringify(docs));

      createdSchemas.push(schema);
      await openDataGateway(page);
      const modal = new ImportSchemaModal(page);
      await modal.open();
      await modal.chooseAndReview(filePath);
      await modal.expectRowStatus(schema, "New");
      await modal.importSelected();
      await expect(modal.getResultGroup("created")).toContainText(schema, { timeout: 90_000 });
      await modal.close();
      await publishPendingSchemas(page, schema);
    });

    await test.step("Fixture 2: wait until the gateway serves the list field", async () => {
      await playground.goto(resolveDataProjectId(page) ?? undefined);
      await playground.selectGraphQL();
      await expect
        .poll(
          async () => {
            const body = await send('{ __type(name: "Query") { fields { name } } }');
            const type = body.data?.__type as
              { fields?: Array<{ name: string }> } | null | undefined;
            listField =
              (type?.fields ?? []).map((f) => f.name).find((n) => n === `get${schema}s`) ?? "";
            return listField;
          },
          { timeout: 120_000, intervals: [2_000, 5_000] },
        )
        .toBe(`get${schema}s`);
    });

    await test.step("Fixture 3: seed t01-t12 tagged mock-data", async () => {
      const insert = `insert${schema}`;
      const rows = titles.map(
        (title, i) =>
          `m${i}: ${insert}(input: { Title: "${title}", Count: ${i + 1}, Active: true, Status: Open, ` +
          `Secret: "${secret}", Due: "2026-01-02T03:04:05Z", Tags: ["mock-data"] }) { acknowledged }`,
      );
      // The gateway allows at most 10 root fields per operation (DATA_GATEWAY_TOO_MANY_ROOT_FIELDS).
      for (const chunk of [rows.slice(0, 6), rows.slice(6)]) {
        const body = await send(`mutation { ${chunk.join(" ")} }`);
        expect(body.errors).toBeUndefined();
      }
    });

    const ids = new Map<string, string>();
    await test.step("Fixture 3: read the seeded ItemIds", async () => {
      const body = await send(
        `{ ${listField}(paging: { pageNo: 1, pageSize: 100 }) { items { ItemId Title } totalCount } }`,
      );
      const items = (body.data?.[listField] as { items: Array<{ ItemId: string; Title: string }> })
        .items;
      for (const item of items) ids.set(item.Title, item.ItemId);
      expect([...ids.keys()].sort()).toEqual(titles);
    });

    await test.step("#55 step 1: table view, page size 10, actions column and ⋯; no record request on load; a Title cell copies (H1, C16)", async () => {
      const records = record(page, isRecordRequest);
      await openDataTab();
      await expect(ui.table().getByRole("columnheader", { name: "Actions" })).toBeVisible();
      await expect(ui.rowMenus()).toHaveCount(10);
      records.stop();
      expect(
        records.seen.map((r) => r.url()),
        "record REST requests on load",
      ).toEqual([]);
      // The value cell's hover-reveal copy button (CopyToClipboardButton, isHoverable).
      const cell = ui.cell("t01");
      await cell.hover();
      await cell.getByRole("button").click();
      await expect
        .poll(() => page.evaluate(() => navigator.clipboard.readText()), { timeout: 10_000 })
        .toBe("t01");
    });

    await test.step("#55 step 2: list view has ⋯ in card headers; JSON view has none (H2)", async () => {
      await ui.viewToggle("List view").click();
      await expect(ui.rowMenus().first()).toBeVisible({ timeout: 15_000 });
      await expect(ui.rowMenus()).toHaveCount(10);
      await ui.viewToggle("JSON view").click();
      await expect(ui.rowMenus()).toHaveCount(0);
      await ui.viewToggle("Table view").click();
      await expect(ui.rowMenus()).toHaveCount(10, { timeout: 15_000 });
    });

    let recordGet: Request | null = null;
    await test.step("#55 step 3: Edit t02 reads without Secret; PII input empty password; System fields; enum options (H3, H4, H5, H15, C10)", async () => {
      if (isLive !== true) {
        test.info().annotations.push({
          type: "blocked-by-Q3",
          description: `isLive is ${String(isLive)}: Edit/Delete enabled depends on #55 Q3`,
        });
      }
      await ui.openMenu("t02");
      await expect(ui.editItem()).toBeEnabled();
      await expect(ui.deleteItem()).toBeEnabled();
      const get = page.waitForRequest((r) => r.method() === "GET" && isRecordRequest(r), {
        timeout: 30_000,
      });
      await ui.editItem().click();
      recordGet = await get;
      const select = new URL(recordGet.url()).searchParams.get("select") ?? "";
      expect(select.split(",")).not.toContain("Secret");
      await expect(ui.drawer()).toBeVisible();
      await expect(ui.input("Title")).toHaveValue("t02", { timeout: 30_000 });
      await expect(ui.input("Secret")).toHaveValue("");
      await expect(ui.input("Secret")).toHaveAttribute("type", "password");
      expect(await page.content()).not.toContain(secret);
      // "System fields" is a collapsed section (a button); open it to see ItemId.
      await ui.drawer().getByRole("button", { name: "System fields" }).click();
      await expect(ui.drawer().getByText("ItemId", { exact: true })).toBeVisible();
      await ui.input("Status").click();
      await expect(page.getByRole("option")).toHaveText(["Open", "Closed"]);
      await page.keyboard.press("Escape");
    });

    await test.step("#55 step 4: Title t02-edited and Count 42, Save -> PATCH body exactly those two; toast; row refetched (H6, H7)", async () => {
      await ui.input("Title").fill("t02-edited");
      await ui.input("Count").fill("42");
      const patch = page.waitForRequest((r) => r.method() === "PATCH" && isRecordRequest(r), {
        timeout: 30_000,
      });
      await ui.saveButton().click();
      expect((await patch).postDataJSON()).toEqual({ Title: "t02-edited", Count: 42 });
      await expect(ui.toast("Record saved")).toBeVisible({ timeout: 30_000 });
      await expect(ui.row("t02-edited")).toBeVisible({ timeout: 30_000 });
      await expect(ui.row("t02-edited")).toContainText("42");
    });

    await test.step("#55 step 5: reopen without changes -> Save disabled; Esc returns focus to the row's ⋯ (C1, C18)", async () => {
      await ui.openMenu("t02-edited");
      await ui.editItem().click();
      await expect(ui.input("Title")).toHaveValue("t02-edited", { timeout: 30_000 });
      await expect(ui.saveButton()).toBeDisabled();
      await page.keyboard.press("Escape");
      await expect(ui.drawer()).toBeHidden({ timeout: 10_000 });
      await expect(ui.rowMenu("t02-edited")).toBeFocused({ timeout: 10_000 });
    });

    await test.step("#55 step 6: Edit t03, Title t04 -> 409, message under Title, drawer open, no list refetch (C2)", async () => {
      await ui.openMenu("t03");
      await ui.editItem().click();
      await expect(ui.input("Title")).toHaveValue("t03", { timeout: 30_000 });
      await ui.input("Title").fill("t04");
      const lists = record(page, isListRequest);
      const response = page.waitForResponse(
        (r) => r.request().method() === "PATCH" && isRecordRequest(r.request()),
        {
          timeout: 30_000,
        },
      );
      await ui.saveButton().click();
      expect((await response).status()).toBe(409);
      const titleError = ui
        .input("Title")
        .locator("xpath=following-sibling::p[contains(@class,'text-destructive')]");
      await expect(titleError).toBeVisible({ timeout: 10_000 });
      await expect(ui.drawer()).toBeVisible();
      lists.stop();
      expect(lists.seen, "list refetches after the 409").toHaveLength(0);
    });

    await test.step("#55 step 7: Edit t03, type a new Secret, Save -> PATCH contains Secret, 200 (H8)", async () => {
      await ui.input("Title").fill("t03");
      await ui.input("Secret").fill("new-secret");
      const response = page.waitForResponse(
        (r) => r.request().method() === "PATCH" && isRecordRequest(r.request()),
        {
          timeout: 30_000,
        },
      );
      await ui.saveButton().click();
      const patch = await response;
      expect(patch.request().postDataJSON()).toHaveProperty("Secret", "new-secret");
      expect(patch.status()).toBe(200);
      await expect(ui.drawer()).toBeHidden({ timeout: 15_000 });
    });

    await test.step("#55 step 8: t05 deleted elsewhere; Edit in the stale tab -> 404 toast, drawer closed, one refetch, t05 gone (C3)", async () => {
      // The §10 names the playground's REST tab; the same DELETE is sent with the headers the
      // console's own record GET carried, which leaves this Data tab stale in the same way.
      const get = recordGet as unknown as Request;
      const headers = Object.fromEntries(
        Object.entries(await get.allHeaders()).filter(
          ([k]) => k === "authorization" || k.startsWith("x-"),
        ),
      );
      const base = get.url().split(`/${schema}/`)[0];
      const removed = await page.request.delete(`${base}/${schema}/${ids.get("t05")}`, { headers });
      expect(removed.status()).toBe(200);

      const lists = record(page, isListRequest);
      await ui.openMenu("t05");
      const response = page.waitForResponse(
        (r) => r.request().method() === "GET" && isRecordRequest(r.request()),
        {
          timeout: 30_000,
        },
      );
      await ui.editItem().click();
      expect((await response).status()).toBe(404);
      await expect(ui.toast(/Couldn't load the record|Couldn't use this record/)).toBeVisible({
        timeout: 15_000,
      });
      await expect(ui.drawer()).toBeHidden({ timeout: 15_000 });
      await expect(ui.row("t05")).toHaveCount(0, { timeout: 30_000 });
      lists.stop();
      expect(lists.seen).toHaveLength(1);
    });

    await test.step("#55 step 9: page 2 (one row): Delete -> 'archived' -> DELETE without query, 200; page 1, one fewer (H9, H10, H11, C14)", async () => {
      await expect(ui.pageIndicator()).toHaveText("Page 1 of 2", { timeout: 15_000 });
      await ui.nextPage().click();
      await expect(ui.pageIndicator()).toHaveText("Page 2 of 2", { timeout: 15_000 });
      await expect(ui.rowMenus()).toHaveCount(1, { timeout: 15_000 });
      await ui.rowMenus().first().click();
      await ui.deleteItem().click();
      await expect(ui.deleteDialog()).toBeVisible();
      await expect(ui.deleteDialog()).toContainText("archived");
      const response = page.waitForResponse(
        (r) => r.request().method() === "DELETE" && isRecordRequest(r.request()),
        {
          timeout: 30_000,
        },
      );
      await ui.deleteDialog().getByRole("button", { name: "Delete", exact: true }).click();
      const deleted = await response;
      expect(deleted.url()).not.toContain("?");
      expect(deleted.status()).toBe(200);
      await expect(ui.toast("Record deleted")).toBeVisible({ timeout: 15_000 });
      // 10 rows remain: the pagination bar hides on a single page of 10 (shared Pagination).
      await expect(ui.rowMenus()).toHaveCount(10, { timeout: 30_000 });
      if (await ui.pageIndicator().isVisible())
        await expect(ui.pageIndicator()).toHaveText("Page 1 of 1");
    });

    await test.step("#55 step 10: projection Title only -> the list request selects ItemId, no ItemId column, Edit still reads (H12)", async () => {
      await page.getByRole("button", { name: "Column", exact: true }).click();
      const popover = page.getByRole("dialog").filter({ hasText: "Column" });
      await expect(popover).toBeVisible();
      const titleBox = popover.getByRole("checkbox", { name: "Title", exact: true });
      // Start from nothing ticked, then tick Title only.
      for (const box of await popover.getByRole("checkbox").all()) {
        if (await box.isChecked()) await box.click();
      }
      await titleBox.click();
      const list = page.waitForRequest(isListRequest, { timeout: 30_000 });
      await popover.getByRole("button", { name: "Apply", exact: true }).click();
      const body = (await list).postData() ?? "";
      expect(body).toMatch(/\bItemId\b/);
      expect(body).toMatch(/\bTitle\b/);
      expect(body).not.toMatch(/\bCount\b/);
      await expect(ui.table().getByRole("columnheader", { name: "ItemId" })).toHaveCount(0, {
        timeout: 15_000,
      });
      const firstTitle = (
        await ui.table().getByRole("row").nth(1).getByRole("cell").first().innerText()
      ).trim();
      await ui.rowMenus().first().click();
      const get = page.waitForRequest((r) => r.method() === "GET" && isRecordRequest(r), {
        timeout: 30_000,
      });
      await ui.editItem().click();
      await get;
      await expect(ui.drawer()).toBeVisible();
      test.info().annotations.push({ type: "step 10 row", description: firstTitle });
      await page.keyboard.press("Escape");
      await expect(ui.drawer()).toBeHidden({ timeout: 10_000 });
    });

    await test.step("#55 step 12 (#162): introspection unavailable -> the form-built list selects the access lists and lists the same records; Edit disabled with the reason, no request; Delete works (C9)", async () => {
      type ListResult = { items: Array<Record<string, unknown>>; totalCount: number };
      const listOf = (body: GqlBody) => body.data?.[listField] as ListResult | null | undefined;
      const accessFields = ["Create", "Read", "Update", "Delete"];

      // Baseline with introspection available: the list query built from the published type (#162 H12).
      const baselineResponse = page.waitForResponse((r) => isListRequest(r.request()), {
        timeout: 60_000,
      });
      await page.reload({ waitUntil: "domcontentloaded" });
      await openDataTab();
      const baselineBody = (await (await baselineResponse).json()) as GqlBody;
      expect(baselineBody.errors ?? []).toEqual([]);
      const baseline = listOf(baselineBody);
      expect(baseline?.items.length).toBeGreaterThan(0);

      const abortIntrospection = (route: Route) =>
        (route.request().postData() ?? "").includes("__schema") ? route.abort() : route.fallback();
      await page.route("**/gateway", abortIntrospection);
      try {
        // #162 H1, H5, C11: the list goes out after the client's 15 s introspection wait.
        const fallbackResponse = page.waitForResponse((r) => isListRequest(r.request()), {
          timeout: 45_000,
        });
        await page.reload({ waitUntil: "domcontentloaded" });
        await openDataTab();
        const fallback = await fallbackResponse;
        const { query } = JSON.parse(fallback.request().postData() ?? "{}") as { query?: string };
        // #162 H1: each access field carries { Roles UserIds Permissions }, never a bare line.
        for (const name of accessFields) {
          const block = (query ?? "").split(`${name} {`)[1]?.split("}")[0] ?? "";
          expect(block, `${name} selection`).toMatch(/\bRoles\b/);
          expect(block, `${name} selection`).toMatch(/\bUserIds\b/);
          expect(block, `${name} selection`).toMatch(/\bPermissions\b/);
        }
        // #162 H5: status 200, no errors, the same records as with introspection.
        expect(fallback.status()).toBe(200);
        const fallbackBody = (await fallback.json()) as GqlBody;
        expect(fallbackBody.errors ?? []).toEqual([]);
        const rows = listOf(fallbackBody);
        expect(rows?.totalCount).toBe(baseline?.totalCount);
        expect(rows?.items.map((i) => i.ItemId)).toEqual(baseline?.items.map((i) => i.ItemId));
        for (const item of rows?.items ?? []) {
          expect(item).toEqual(baseline?.items.find((b) => b.ItemId === item.ItemId));
        }
        await expect(ui.rowMenus()).toHaveCount(rows?.items.length ?? -1, { timeout: 15_000 });
        await expect(page.getByText("No data found")).toBeHidden();

        // #55 C9 / #162 H13, C13: Edit disabled with the reason, no request; Delete works.
        const reason =
          "The published schema couldn't be loaded, so records can't be edited. Reload the page to try again.";
        await expect(async () => {
          await ui.rowMenus().first().click();
          await expect(ui.menu().getByText(reason)).toBeVisible({ timeout: 2_000 });
        }).toPass({ timeout: 45_000 });
        await expect(ui.editItem()).toBeDisabled();
        const records = record(page, isRecordRequest);
        await ui
          .editItem()
          .click({ force: true })
          .catch(() => {});
        records.stop();
        expect(records.seen).toHaveLength(0);
        if (isLive === true) {
          await expect(ui.deleteItem()).toBeEnabled();
          const response = page.waitForResponse(
            (r) => r.request().method() === "DELETE" && isRecordRequest(r.request()),
            { timeout: 30_000 },
          );
          await ui.deleteItem().click();
          await ui.deleteDialog().getByRole("button", { name: "Delete", exact: true }).click();
          expect((await response).status()).toBe(200);
          await expect(ui.rowMenus()).toHaveCount(9, { timeout: 30_000 });
        } else {
          test.info().annotations.push({
            type: "blocked-by-Q3",
            description: `step 12 Delete-enabled not asserted: isLive is ${String(isLive)} (#55 Q3)`,
          });
          await page.keyboard.press("Escape");
        }

        // #162 step 12b (H6, H7, C1, C7, C10, C16): the pre-fix query (bare Create), sent to the real gateway.
        const bareCreate = (route: Route) => {
          if (!isListRequest(route.request())) return route.fallback();
          const body = JSON.parse(route.request().postData() ?? "{}") as { query: string };
          body.query = body.query.replace(/\bCreate \{[^}]*\}/g, "Create");
          return route.continue({ postData: JSON.stringify(body) });
        };
        await page.route("**/gateway", bareCreate);
        try {
          const rejected = page.waitForResponse((r) => isListRequest(r.request()), {
            timeout: 30_000,
          });
          await ui.refreshButton().click();
          const response = await rejected;
          expect(response.status()).toBe(200);
          const body = (await response.json()) as GqlBody;
          expect(body.errors?.length ?? 0).toBeGreaterThan(0);
          expect(listOf(body) ?? null).toBeNull();
          await expect(page.getByText("Failed to fetch data")).toBeVisible({ timeout: 15_000 });
          await expect(page.getByText("The gateway couldn't run the list query.")).toBeVisible();
          await expect(page.getByText("No data found")).toBeHidden();
          const details = page.getByRole("button", { name: "Show details" });
          await expect(details).toHaveAttribute("aria-expanded", "false");
          // H7: keyboard toggle.
          await details.focus();
          await page.keyboard.press("Enter");
          const toggle = page.getByRole("button", { name: "Hide details" });
          await expect(toggle).toHaveAttribute("aria-expanded", "true");
          const detailsText = page.locator(`[id="${await toggle.getAttribute("aria-controls")}"]`);
          await expect(detailsText).toContainText(
            "A composite type always needs to specify a selection set",
          );
          // C7: the error state sends nothing on its own.
          const lists = record(page, isListRequest);
          await page.waitForTimeout(5_000);
          lists.stop();
          expect(lists.seen).toHaveLength(0);
          // C16 / design review: the expanded state at both representative viewports.
          for (const [width, height] of [
            [1440, 900],
            [390, 844],
          ]) {
            await page.setViewportSize({ width, height });
            // A narrow layout may render the tab again: re-expand the details and find them anew.
            const showDetails = page.getByRole("button", { name: "Show details" });
            if (await showDetails.isVisible()) await showDetails.click();
            const expanded = page.getByRole("button", { name: "Hide details" });
            await expect(expanded).toHaveAttribute("aria-expanded", "true");
            const shown = page.locator(`[id="${await expanded.getAttribute("aria-controls")}"]`);
            await expect(shown).toContainText(
              "A composite type always needs to specify a selection set",
            );
            // C16: the details wrap inside their box; the page's own overflow is recorded.
            const detailsOverflow = await shown.evaluate((el) => el.scrollWidth - el.clientWidth);
            expect(detailsOverflow, `details overflow at ${width}px`).toBeLessThanOrEqual(0);
            const pageOverflow = await page.evaluate(
              () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
            );
            test.info().annotations.push({
              type: "step 12b page overflow",
              description: `${width}x${height}: ${pageOverflow}px`,
            });
            await test.info().attach(`step-12b-rejected-${width}x${height}.png`, {
              body: await page.screenshot(),
              contentType: "image/png",
            });
          }
          await page.setViewportSize({ width: 1440, height: 900 });
        } finally {
          await page.unroute("**/gateway", bareCreate);
        }

        // #162 step 12c (H9, real gateway, status-agnostic): an unpublished field in the list query.
        const missingField = (route: Route) => {
          if (!isListRequest(route.request())) return route.fallback();
          const body = JSON.parse(route.request().postData() ?? "{}") as { query: string };
          body.query = body.query.replace(/\bItemId\b/, "ItemId\n      ZzMissing144");
          return route.continue({ postData: JSON.stringify(body) });
        };
        await page.route("**/gateway", missingField);
        try {
          const missing = page.waitForResponse((r) => isListRequest(r.request()), {
            timeout: 30_000,
          });
          await ui.refreshButton().click();
          const response = await missing;
          test.info().annotations.push({
            type: "step 12c status",
            description: `list response status ${response.status()} (200: #162 path; 400: existing path)`,
          });
          await expect(
            page.getByText("The live version doesn't have these fields yet:"),
          ).toBeVisible({
            timeout: 15_000,
          });
          await expect(page.getByText(/^ZzMissing144 \(on .+\)$/)).toBeVisible();
        } finally {
          await page.unroute("**/gateway", missingField);
        }

        // #162 H11: recovery with introspection still blocked: one list request, rows, no error.
        const lists = record(page, isListRequest);
        const recovered = page.waitForResponse((r) => isListRequest(r.request()), {
          timeout: 30_000,
        });
        await ui.refreshButton().click();
        expect((await recovered).status()).toBe(200);
        await expect(ui.rowMenus().first()).toBeVisible({ timeout: 15_000 });
        await expect(page.getByText("Failed to fetch data")).toBeHidden();
        lists.stop();
        expect(lists.seen).toHaveLength(1);
      } finally {
        await page.unroute("**/gateway", abortIntrospection);
      }
    });
    // Cleanup: the afterEach deletes dg_rec (its records are tagged mock-data).
  });
});
