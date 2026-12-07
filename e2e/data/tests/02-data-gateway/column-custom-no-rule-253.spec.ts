import { expect, type APIRequestContext, type APIResponse } from "@playwright/test";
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
 * #271 (story #253): the Data Gateway refuses writes to a field whose own Create/Edit access is Custom and that
 * no column rule covers. §10 steps 1-13, one `test.step` per step, as rest-batch-252.spec.ts does.
 *
 * The caller under test is anonymous (only x-blocks-key), from a request context of its own with no cookies:
 * `page.request` carries the console's session cookie, which the host turns into the console's impersonated
 * token on same-origin /api calls, so it would pass even with the bug in place. The console helper (impersonated,
 * exempt) is used for fixtures and read-backs only. Signed-in user, application-token and batch callers are covered
 * by the server tests (spec §12).
 */

const ts = Date.now();
const schema = `E2eCls253_${ts}`;
const createdSchemas: string[] = [];

const CHANGE_REFUSED = "You don't have permission to change OwnerUserId on this record.";
const SET_REFUSED = "You don't have permission to set OwnerUserId on this record.";

/** security/change body values (Genesis ServiceEnums): PolicyType RLS 0 / CLS 1; WRITE 1, EDIT 2; Inherited 0, Public 2, Custom 3. */
const RLS = 0;
const CLS = 1;
const CREATE = 1;
const EDIT = 2;
const INHERITED = 0;
const PUBLIC = 2;
const CUSTOM = 3;

type FieldError = { field?: string; message?: string; validationType?: string };
type Problem = { code?: string; errorCode?: string; errors?: FieldError[] };

const columnAccessError = async (response: APIResponse, message: string) => {
  expect(response.status(), "column rule refusal status").toBe(400);
  const body = (await response.json()) as Problem;
  expect(body.code ?? body.errorCode).toBe("VALIDATION_ERROR");
  expect(body.errors ?? []).toContainEqual(
    expect.objectContaining({ field: "OwnerUserId", message, validationType: "ColumnAccess" }),
  );
};

test.describe("feature: own-Custom field with no column rule refuses writes (#271, story #253)", () => {
  // Schema with two fields, two publishes and up to two 120 s waits for them to go live.
  test.setTimeout(900_000);

  test.afterEach(async ({ page }) => {
    await deleteSchemas(page, createdSchemas.splice(0));
  });

  test("anonymous writes to OwnerUserId are refused until it is set back to Inherited (#271 §10 steps 1-13)", async ({
    page,
    playwright,
  }) => {
    await openEnvironment(page);
    await page.setViewportSize({ width: 1440, height: 900 });

    let consoleHelper: ConsoleApi | undefined;
    let anonymous: APIRequestContext | undefined;
    let schemaId = "";
    let r1 = "";

    const consoleApi = (): ConsoleApi => {
      if (!consoleHelper) throw new Error("console helper not ready");
      return consoleHelper;
    };
    const caller = (): APIRequestContext => {
      if (!anonymous) throw new Error("anonymous caller not ready");
      return anonymous;
    };
    const gateway = `/api/data/gateway/${schema}`;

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

    /** Publishes the pending drafts, then waits until the gateway serves the schema (up to 120 s). */
    const publishAndWait = async () => {
      await openDataGateway(page);
      await publishPendingSchemas(page, schema);
      await expect
        .poll(async () => (await consoleApi().get(`${gateway}?pageNo=1&pageSize=1`)).status(), {
          timeout: 120_000,
          intervals: [2_000, 5_000],
        })
        .toBe(200);
    };

    const readR1 = async () => {
      const response = await consoleApi().get(`${gateway}/${encodeURIComponent(r1)}`);
      expect(response.status(), "console read of r1").toBe(200);
      return (await response.json()) as { OwnerUserId?: string; Title?: string };
    };

    try {
      await test.step("Step 1: create the schema with Title and OwnerUserId (not published)", async () => {
        // Listed first: afterEach skips a name it cannot find, and a failure after the server created the
        // schema must not leak it.
        createdSchemas.push(schema);
        await createSchema(page, schema);
        await addStringField(page, "Title");
        await addStringField(page, "OwnerUserId");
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
      });

      await test.step("Step 2: schema Create/Edit Public; OwnerUserId's own Create/Edit Custom, no rule", async () => {
        await securityChange(RLS, CREATE, PUBLIC, []);
        await securityChange(RLS, EDIT, PUBLIC, []);
        await securityChange(CLS, CREATE, CUSTOM, ["OwnerUserId"]);
        await securityChange(CLS, EDIT, CUSTOM, ["OwnerUserId"]);
      });

      await test.step(
        "Step 3: publish and wait until the gateway serves the schema",
        publishAndWait,
      );

      await test.step("Step 4: seed r1 through the console (impersonated: exempt)", async () => {
        const response = await consoleApi().post(gateway, { Title: "A", OwnerUserId: "u1" });
        expect([200, 201], "console insert of r1").toContain(response.status());
        r1 = ((await response.json()) as { itemId?: string }).itemId ?? "";
        expect(r1, "r1 itemId").not.toBe("");
      });

      await test.step("Step 5: the caller under test is anonymous", async () => {
        const api = consoleApi();
        // The console authenticates by cookie and takes its tenant from the token, so its x-blocks-key need
        // not be the project's. An anonymous call takes the tenant from x-blocks-key alone, so use the
        // project's key from the Overview's copy button (as graphql-column-guard-249.spec.ts does).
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
          // Only the key: with the project's key, an Origin/Referer outside the project's allowed domains is
          // refused with 406 Invalid_Origin_Or_Referer before any rule runs.
          extraHTTPHeaders: { "x-blocks-key": projectKey },
        });
        const probe = await caller().get("/api/data/schemas?PageNo=1&PageSize=1", {
          failOnStatusCode: false,
        });
        if (probe.status() === 200) throw new Error("caller is not anonymous");
        expect([401, 403]).toContain(probe.status());
      });

      await test.step("Step 6: GraphQL update of OwnerUserId is refused (H1, C11)", async () => {
        const response = await caller().post("/api/data/gateway", {
          data: {
            query: `mutation { update${schema}(where:{ItemId:{eq:"${r1}"}}, input:{OwnerUserId:"u2"}) { acknowledged totalImpactedData } }`,
          },
          failOnStatusCode: false,
        });
        const body = (await response.json()) as {
          errors?: { message?: string; extensions?: { code?: string } }[];
        };
        expect(body.errors?.[0]?.extensions?.code).toBe("VALIDATION_ERROR");
        expect(body.errors?.[0]?.message).toContain(CHANGE_REFUSED);
      });

      await test.step("Step 7: REST PATCH of OwnerUserId is refused (H3)", async () => {
        const response = await caller().patch(`${gateway}/${encodeURIComponent(r1)}`, {
          data: { OwnerUserId: "u2" },
          failOnStatusCode: false,
        });
        await columnAccessError(response, CHANGE_REFUSED);
      });

      await test.step("Step 8: sending the stored OwnerUserId back is accepted (H6)", async () => {
        const response = await caller().patch(`${gateway}/${encodeURIComponent(r1)}`, {
          data: { OwnerUserId: "u1", Title: "B" },
          failOnStatusCode: false,
        });
        expect(response.status(), "PATCH with the stored value").toBe(200);
      });

      await test.step("Step 9: REST create that sets OwnerUserId is refused (H2, H3)", async () => {
        const response = await caller().post(gateway, {
          data: { Title: "C", OwnerUserId: "u3" },
          failOnStatusCode: false,
        });
        await columnAccessError(response, SET_REFUSED);
      });

      await test.step("Step 10: REST create without OwnerUserId is accepted (H7 on create)", async () => {
        const response = await caller().post(gateway, {
          data: { Title: "D" },
          failOnStatusCode: false,
        });
        expect([200, 201], "create without the protected field").toContain(response.status());
        expect(((await response.json()) as { itemId?: string }).itemId).toBeTruthy();
      });

      await test.step("Step 11: a client null for OwnerUserId is ignored, Title applied (C16, D14)", async () => {
        const response = await caller().patch(`${gateway}/${encodeURIComponent(r1)}`, {
          data: { OwnerUserId: null, Title: "E" },
          failOnStatusCode: false,
        });
        expect(response.status(), "PATCH with a null OwnerUserId").toBe(200);
      });

      await test.step("Step 12: nothing refused was written (C8, C16)", async () => {
        const stored = await readR1();
        expect(stored.OwnerUserId, "steps 6, 7 and 11 left OwnerUserId as stored").toBe("u1");
        expect(stored.Title, "steps 8 and 11 applied Title").toBe("E");
        const list = await consoleApi().post(`${gateway}:query`, { where: { Title: { eq: "C" } } });
        expect(list.status(), "console list where Title eq C").toBe(200);
        expect(
          ((await list.json()) as { items?: unknown[] }).items,
          "step 9 stored nothing",
        ).toEqual([]);
      });

      await test.step("Step 13: back to Inherited and published, the change is accepted (H12)", async () => {
        await securityChange(CLS, EDIT, INHERITED, ["OwnerUserId"]);
        await openDataGateway(page);
        await publishPendingSchemas(page, schema);
        // A refused write stores nothing, so polling the write itself is safe.
        await expect
          .poll(
            async () =>
              (
                await caller().patch(`${gateway}/${encodeURIComponent(r1)}`, {
                  data: { OwnerUserId: "u2" },
                  failOnStatusCode: false,
                })
              ).status(),
            { timeout: 120_000, intervals: [5_000] },
          )
          .toBe(200);
        expect((await readR1()).OwnerUserId).toBe("u2");
      });
    } finally {
      await anonymous?.dispose();
    }
  });
});
