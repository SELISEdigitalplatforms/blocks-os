import { expect, type APIRequestContext } from "@playwright/test";
import { test } from "../../support/test-base";
import { openEnvironment } from "../../support/navigation";
import { openDataGateway } from "../../support/open-data-gateway";
import {
  addStringField,
  createSchema,
  deleteSchemas,
  publishPendingSchemas,
} from "../../support/schema-helpers";
import { signedInConsoleApi, type ConsoleApi } from "../../support/console-api";
import { readDataProject } from "../../support/data-project";

/**
 * #311 (story #309): a where on a field that a read column rule protects judges each row on the value the caller
 * sees there: the stored value where the rule lets the caller read the field, null where it hides it (309-D2).
 * §10 steps 1-5, one `test.step` per step. #312 (§10) changes step 4: an order on that field off the fast path
 * sorts on the same shown value instead of being refused (309-D9).
 *
 * The caller under test is anonymous (only x-blocks-key, 249-D10), from a request context of its own with no
 * cookies, as in column-custom-no-rule-253.spec.ts: `page.request` carries the console's session cookie, which the
 * host turns into the console's impersonated (exempt) token. The console helper is used for fixtures only. Signed-in
 * callers, mutations, deny rules and the fast path are covered by the server tests (spec §12).
 */

const ts = Date.now();
const schema = `E2eCls309_${ts}`;
const createdSchemas: string[] = [];

/** Genesis ServiceEnums as the console API takes them: RLS 0 / CLS 1; READ 0; Public 2, Custom 3. */
const RLS = 0;
const CLS = 1;
const READ = 0;
const PUBLIC = 2;
const CUSTOM = 3;
/** Rule enums: ConditionSource SCHEMA_FIELD 1, STATIC_VALUE 2; PolicyOperator EQUAL 0; logical AND 0. */
const SCHEMA_FIELD = 1;
const STATIC_VALUE = 2;
const EQUAL = 0;
const AND = 0;

type Row = { ItemId: string; Title?: string | null; Secret?: string | null };
type GqlBody = {
  data?: Record<string, { items: Row[]; totalCount?: number } | null> | null;
  errors?: { message?: string; extensions?: { code?: string } }[];
};

test.describe("feature: a where on a column-protected field sees null where the field is hidden (#311, story #309)", () => {
  // Schema with three fields, one publish with a 120 s wait, and about ten API calls.
  test.setTimeout(900_000);

  test.afterEach(async ({ page }) => {
    await deleteSchemas(page, createdSchemas.splice(0));
  });

  test("anonymous caller: where, totalCount and REST judge Secret per row; an order on it sorts on the shown value (#311 §10 steps 1-5, #312 §10)", async ({
    page,
    playwright,
  }) => {
    await openEnvironment(page);
    await page.setViewportSize({ width: 1440, height: 900 });

    let consoleHelper: ConsoleApi | undefined;
    let anonymous: APIRequestContext | undefined;
    let schemaId = "";
    const ids = new Map<string, string>();

    const consoleApi = (): ConsoleApi => {
      if (!consoleHelper) throw new Error("console helper not ready");
      return consoleHelper;
    };
    const caller = (): APIRequestContext => {
      if (!anonymous) throw new Error("anonymous caller not ready");
      return anonymous;
    };
    const gateway = `/api/data/gateway/${schema}`;
    const listField = `get${schema}s`;
    const id = (title: string) => ids.get(title) ?? `missing ${title}`;

    const securityChange = async (
      policyType: number,
      operation: number,
      accessLevel: number,
      fieldNames: string[],
    ) => {
      const response = await consoleApi().post("/api/data/data-access/security/change", {
        schemaId,
        policyType,
        operation,
        accessLevel,
        fieldNames,
      });
      expect(response.status(), `security/change ${policyType}/${operation}/${accessLevel}`).toBe(
        200,
      );
      expect(((await response.json()) as { isSuccess?: boolean }).isSuccess).toBe(true);
    };

    /** The anonymous caller's GraphQL list, ordered by Title. */
    const graphQlList = async (where: string, order = `[{ field: "Title" }]`) => {
      const response = await caller().post("/api/data/gateway", {
        data: {
          query: `{ ${listField}(where: ${where}, order: ${order}) { items { ItemId Title Secret } totalCount } }`,
        },
        failOnStatusCode: false,
      });
      return (await response.json()) as GqlBody;
    };

    /** The anonymous caller's REST `:query` with the same where, ordered by Title. */
    const restList = async (where: Record<string, unknown>) => {
      const response = await caller().post(`${gateway}:query`, {
        data: {
          where,
          order: [{ field: "Title", direction: "ASC" }],
          select: ["ItemId", "Title", "Secret"],
          includeTotalCount: true,
        },
        failOnStatusCode: false,
      });
      expect(response.status(), `REST :query ${JSON.stringify(where)}`).toBe(200);
      return (await response.json()) as { items?: Row[]; totalCount?: number };
    };

    /** r2's Secret is hidden from the caller (Visible "no"), so every response that lists r2 shows it as null. */
    const expectR2Hidden = (items: Row[], criterion: string) => {
      for (const item of items.filter((row) => row.ItemId === id("b"))) {
        expect(item.Secret ?? null, `${criterion}: Secret is null on r2`).toBeNull();
      }
    };

    try {
      await test.step("Step 1: Public schema; Secret's own Read Custom with a column rule Visible = yes; publish", async () => {
        // Listed first: afterEach skips a name it cannot find, and a failure after the server created the
        // schema must not leak it.
        createdSchemas.push(schema);
        await createSchema(page, schema);
        await addStringField(page, "Title");
        await addStringField(page, "Secret");
        await addStringField(page, "Visible");
        consoleHelper = await signedInConsoleApi(page);
        // info-by-name answers a CollectionDetailResponse, which has no id; the schema list carries it.
        const list = await consoleApi().get(
          `/api/data/schemas?Keyword=${encodeURIComponent(schema)}&PageSize=50&PageNo=1&SchemaType=1`,
        );
        expect(list.status(), "schema list by keyword").toBe(200);
        const items =
          ((await list.json()) as { data?: { items?: { id?: string; schemaName?: string }[] } })
            .data?.items ?? [];
        schemaId = items.find((item) => item.schemaName === schema)?.id ?? "";
        expect(schemaId, "schema id").not.toBe("");

        await securityChange(RLS, READ, PUBLIC, []);
        await securityChange(CLS, READ, CUSTOM, ["Secret"]);
        const policy = await consoleApi().post("/api/data/data-access/policy/create", {
          policyName: `secret-read-visible-${ts}`,
          policyDescription: "",
          policyType: CLS,
          operation: READ,
          schemaName: schema,
          schemaId,
          fieldNames: ["Secret"],
          ruleGroup: {
            logicalOperator: AND,
            rules: [
              {
                leftSource: SCHEMA_FIELD,
                leftOperand: "Visible",
                operator: EQUAL,
                rightSource: STATIC_VALUE,
                rightOperand: "",
                rightOperands: [],
                staticValue: "yes",
              },
            ],
            nestedGroups: [],
          },
          priority: 1,
          isAllowPolicy: true,
        });
        expect(policy.status(), "policy/create").toBe(200);
        expect(((await policy.json()) as { isSuccess?: boolean }).isSuccess).toBe(true);

        await openDataGateway(page);
        await publishPendingSchemas(page, schema);
        await expect
          .poll(async () => (await consoleApi().get(`${gateway}?pageNo=1&pageSize=1`)).status(), {
            timeout: 120_000,
            intervals: [2_000, 5_000],
          })
          .toBe(200);
      });

      await test.step("Step 2: seed r1, r2, r3 through the console (impersonated: exempt)", async () => {
        const rows: Record<string, string>[] = [
          { Title: "a", Secret: "s-a", Visible: "yes" },
          { Title: "b", Secret: "s-b", Visible: "no" },
          { Title: "c", Visible: "yes" },
        ];
        for (const row of rows) {
          const response = await consoleApi().post(gateway, row);
          expect([200, 201], `console insert of ${row.Title}`).toContain(response.status());
          const itemId = ((await response.json()) as { itemId?: string }).itemId ?? "";
          expect(itemId, `${row.Title} itemId`).not.toBe("");
          ids.set(row.Title, itemId);
        }
      });

      await test.step("Step 3a: the caller under test is anonymous (249-D10)", async () => {
        const api = consoleApi();
        // An anonymous call takes the tenant from x-blocks-key alone, so use the project's key from the
        // Overview's copy button (as column-custom-no-rule-253.spec.ts does).
        const dashboardUrl = readDataProject()?.dashboardUrl;
        expect(dashboardUrl, "data project fixture").toBeTruthy();
        await page.goto(dashboardUrl!, { waitUntil: "domcontentloaded" });
        const keyRow = page
          .getByRole("main")
          .getByText("X-Blocks-Key:", { exact: true })
          .locator("..");
        await expect(keyRow).toBeVisible({ timeout: 30_000 });
        await page.context().grantPermissions(["clipboard-read", "clipboard-write"]);
        await keyRow.getByRole("button").click();
        await expect
          .poll(() => page.evaluate(() => navigator.clipboard.readText()), { timeout: 10_000 })
          .toMatch(/^[^*\s]{6,}$/);
        const projectKey = await page.evaluate(() => navigator.clipboard.readText());
        anonymous = await playwright.request.newContext({
          baseURL: api.origin,
          storageState: { cookies: [], origins: [] },
          // Only the key: an Origin/Referer outside the project's allowed domains is refused with 406.
          extraHTTPHeaders: { "x-blocks-key": projectKey },
        });
        const probe = await caller().get("/api/data/schemas?PageNo=1&PageSize=1", {
          failOnStatusCode: false,
        });
        if (probe.status() === 200) throw new Error("caller is not anonymous");
        expect([401, 403]).toContain(probe.status());
      });

      await test.step("Step 3b: GraphQL where on Secret judges each row on the value the caller sees (H3, E3, C2)", async () => {
        const cases: { where: string; expected: string[]; criterion: string }[] = [
          // r2 stores s-b, but its Secret is hidden: it counts as null and never matches.
          {
            where: `{ Secret: { eq: "s-b" } }`,
            expected: [],
            criterion: "H3: hidden value never matches",
          },
          {
            where: `{ Secret: { eq: "s-a" } }`,
            expected: ["a"],
            criterion: "H3: readable value matches",
          },
          {
            where: `{ Secret: { neq: "s-a" } }`,
            expected: ["b", "c"],
            criterion: "E3: null on r2 and r3",
          },
          {
            where: `{ Secret: { in: [null] } }`,
            expected: ["b", "c"],
            criterion: "E3: null where hidden",
          },
        ];
        for (const { where, expected, criterion } of cases) {
          const body = await graphQlList(where);
          expect(body.errors, `${criterion}: errors`).toBeUndefined();
          const result = body.data?.[listField];
          expect(result, `${criterion}: list`).toBeTruthy();
          expect(
            result!.items.map((item) => item.ItemId),
            `${criterion}: ids`,
          ).toEqual(expected.map(id));
          // C2: totalCount counts the same rows as items.
          expect(result!.totalCount, `C2 (${criterion}): totalCount`).toBe(expected.length);
          expectR2Hidden(result!.items, criterion);
        }
      });

      await test.step("Step 3c: REST :query with the same where returns the same ids and count (H10, C2)", async () => {
        const cases: { where: Record<string, unknown>; expected: string[] }[] = [
          { where: { Secret: { eq: "s-b" } }, expected: [] },
          { where: { Secret: { eq: "s-a" } }, expected: ["a"] },
          { where: { Secret: { neq: "s-a" } }, expected: ["b", "c"] },
          { where: { Secret: { in: [null] } }, expected: ["b", "c"] },
        ];
        for (const { where, expected } of cases) {
          const body = await restList(where);
          const items = body.items ?? [];
          expect(
            items.map((item) => item.ItemId),
            `H10: REST ${JSON.stringify(where)}`,
          ).toEqual(expected.map(id));
          expect(body.totalCount, `C2: REST totalCount ${JSON.stringify(where)}`).toBe(
            expected.length,
          );
          expectR2Hidden(items, "H10");
        }
      });

      await test.step("Step 4: an order on Secret off the fast path sorts on the value the caller sees (#312 §10, H12)", async () => {
        // r2 (hidden) and r3 (no Secret) both sort as null, so they come first in either order; then r1 (s-a).
        const nullsFirst = [id("b"), id("c")];
        const where = `{ Title: { neq: "none" } }`;

        const ascending = await graphQlList(where, `[{ field: "Secret" }]`);
        expect(ascending.errors, "H12: ascending order is not refused").toBeUndefined();
        const ascIds = ascending.data?.[listField]?.items.map((item) => item.ItemId) ?? [];
        expect(ascIds.slice(0, 2).sort(), "H1/H12: r2 and r3 (null) first").toEqual(
          [...nullsFirst].sort(),
        );
        expect(ascIds[2], "H1/H12: then r1").toBe(id("a"));
        expect(ascending.data?.[listField]?.totalCount, "C5: totalCount as without the order").toBe(
          3,
        );
        expectR2Hidden(ascending.data?.[listField]?.items ?? [], "H12");

        const descending = await graphQlList(where, `[{ field: "Secret", direction: DESC }]`);
        expect(descending.errors, "H12: descending order is not refused").toBeUndefined();
        const descIds = descending.data?.[listField]?.items.map((item) => item.ItemId) ?? [];
        expect(descIds[0], "H1/H12: DESC puts r1 first").toBe(id("a"));
        expect(descIds.slice(1).sort(), "H1/H12: then r2 and r3").toEqual([...nullsFirst].sort());

        // H6: paging over the computed key is stable: pages 1-3 of size 1 give each id exactly once.
        const paged: string[] = [];
        for (const pageNo of [1, 2, 3]) {
          const response = await caller().post("/api/data/gateway", {
            data: {
              query: `{ ${listField}(where: ${where}, order: [{ field: "Secret" }], paging: { pageNo: ${pageNo}, pageSize: 1 }) { items { ItemId } } }`,
            },
            failOnStatusCode: false,
          });
          const body = (await response.json()) as GqlBody;
          expect(body.errors, `H6: page ${pageNo} errors`).toBeUndefined();
          const items = body.data?.[listField]?.items ?? [];
          expect(items, `H6: page ${pageNo} has one row`).toHaveLength(1);
          paged.push(items[0].ItemId);
        }
        expect(paged, "H6: pages 1-3 follow the full order").toEqual(ascIds);
        expect([...paged].sort(), "H6: each id exactly once").toEqual(
          [id("a"), id("b"), id("c")].sort(),
        );

        // H11: REST :query with the same order gives the same ids in the same order.
        const rest = await caller().post(`${gateway}:query`, {
          data: {
            where: { Title: { neq: "none" } },
            order: [{ field: "Secret", direction: "ASC" }],
            select: ["ItemId", "Title", "Secret"],
            includeTotalCount: true,
          },
          failOnStatusCode: false,
        });
        expect(rest.status(), "H11: REST :query order on Secret").toBe(200);
        const restBody = (await rest.json()) as { items?: Row[]; totalCount?: number };
        expect(
          (restBody.items ?? []).map((item) => item.ItemId),
          "H11: REST :query same ids, same order",
        ).toEqual(ascIds);
        expectR2Hidden(restBody.items ?? [], "H11");
      });
    } finally {
      await anonymous?.dispose();
    }
    // Step 5 (clean up): afterEach deletes the schema.
  });
});
