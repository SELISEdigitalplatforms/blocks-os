import fs from "fs";
import path from "path";
import { expect, type APIRequestContext } from "@playwright/test";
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
import { PlaygroundPage } from "../../pages/PlaygroundPage";
import { readDataProject } from "../../support/data-project";

/**
 * #270 (story #249: the Data Gateway's GraphQL enforces column rules on filters, sorts and legacy
 * arguments) §10 steps 1-11.
 *
 * The caller is anonymous (D10): a fresh request context with only the playground's `x-*` headers,
 * no token and no cookies. It is not the root tenant (only impersonated tokens are), the Public
 * schema lets it through, and the masker hides the User-level `Secret` from it, so it meets the same
 * typed and legacy checks as any restricted caller. Role-based callers are covered by the server
 * tests (§12). One test with a `test.step` per step, so the ids flow between steps.
 */

const ts = Date.now();
const schema = `E2eColGuard_${ts}`;
const createdSchemas: string[] = [];

/** Access level numbers of a schema document: 2 Public, 1 "All logged in" (User). */
const PUBLIC = 2;
const USER = 1;

const FIELD_REFUSAL =
  "Field 'Secret' cannot be used in 'where' or 'order': a column access rule protects it.";
const argumentRefusal = (name: string) =>
  `Argument '${name}' cannot be used on this entity: a column access rule protects some of its fields. Use 'where' and 'order' instead.`;

type GqlError = { message?: string; extensions?: { code?: string } };
type GqlBody = { data?: Record<string, unknown> | null; errors?: GqlError[] };
type Row = { ItemId: string; Title?: string | null; Secret?: string | null };
type ListResult = { items: Row[]; totalCount?: number };

test.describe("feature: GraphQL column guard on filters, sorts and legacy arguments (#270)", () => {
  // An import, a publish and a schema delete through the console, plus about fifteen API calls.
  test.setTimeout(600_000);

  let anonymous: APIRequestContext | undefined;

  test.afterEach(async ({ page }) => {
    await anonymous?.dispose();
    anonymous = undefined;
    await deleteSchemas(page, createdSchemas.splice(0));
  });

  test("anonymous caller: typed and legacy filters and sorts on a hidden field are refused, REST alike, root exempt (#270 §10 steps 1-11)", async ({
    page,
    playwright,
  }) => {
    await openEnvironment(page);
    await page.setViewportSize({ width: 1440, height: 900 });
    const listField = `get${schema}s`;
    let graphqlUrl = "";
    let origin = "";
    let rootHeaders: Record<string, string> = {};
    let anonymousHeaders: Record<string, string> = {};
    const ids = new Map<string, string>();

    const post = async (
      context: APIRequestContext,
      headers: Record<string, string>,
      query: string,
    ): Promise<GqlBody> => {
      const response = await context.post(graphqlUrl, {
        headers,
        data: { query },
        failOnStatusCode: false,
      });
      return (await response.json()) as GqlBody;
    };
    const asRoot = (query: string) => post(page.request, rootHeaders, query);
    const asAnonymous = (query: string) => post(anonymous!, anonymousHeaders, query);
    const list = (body: GqlBody) => body.data?.[listField] as ListResult | null | undefined;

    /** One FORBIDDEN error with `message`, and no list returned. */
    const expectRefused = (body: GqlBody, message: string, criterion: string) => {
      expect(body.errors, `${criterion}: errors`).toHaveLength(1);
      expect(body.errors?.[0]?.extensions?.code, `${criterion}: code`).toBe("FORBIDDEN");
      expect(body.errors?.[0]?.message, `${criterion}: message`).toBe(message);
      expect(list(body) ?? null, `${criterion}: no items, no totalCount`).toBeNull();
    };

    await test.step("Fixture 1: import and publish a Public schema with Title and a User-level Secret", async () => {
      const filePath = writeLegacySchemaFile(path.join(test.info().outputDir, `${schema}.json`), [
        legacySchemaDocument(schema, [
          { Name: "Title", Type: "String" },
          { Name: "Secret", Type: "String" },
        ]),
      ]);
      // Schema-level Read, Write, Edit and Delete Public; Secret's own Read level User.
      const docs = JSON.parse(fs.readFileSync(filePath, "utf8")) as Array<Record<string, unknown>>;
      const doc = docs[0] as Record<string, unknown> & { Fields: Array<Record<string, unknown>> };
      for (const key of [
        "ReadAccessLevel",
        "WriteAccessLevel",
        "EditAccessLevel",
        "DeleteAccessLevel",
      ]) {
        doc[key] = PUBLIC;
      }
      for (const field of doc.Fields) {
        for (const key of [
          "ReadAccessLevel",
          "WriteAccessLevel",
          "EditAccessLevel",
          "DeleteAccessLevel",
        ]) {
          field[key] = PUBLIC;
        }
        if (field.Name === "Secret") field.ReadAccessLevel = USER;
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

    await test.step("Fixture 2: capture the gateway URL and root headers from the playground", async () => {
      const playground = new PlaygroundPage(page);
      await playground.goto(resolveDataProjectId(page) ?? undefined);
      await playground.selectGraphQL();
      const request = (await playground.executeQuery()).request();
      graphqlUrl = request.url();
      origin = new URL(graphqlUrl).origin;
      const all = await request.allHeaders();
      rootHeaders = Object.fromEntries(
        Object.entries(all).filter(([key]) => key === "authorization" || key.startsWith("x-")),
      );
      anonymousHeaders = Object.fromEntries(
        Object.entries(all).filter(([key]) => key.startsWith("x-")),
      );
      expect(Object.keys(anonymousHeaders), "x-blocks-key on the playground's request").toContain(
        "x-blocks-key",
      );
      expect(Object.keys(anonymousHeaders)).not.toContain("authorization");

      // The playground authenticates by cookie, and an authenticated call takes its tenant from the
      // token, so its x-blocks-key need not be the project's. An anonymous call takes the tenant from
      // x-blocks-key alone, so use the project's key from the Overview's copy button.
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
      test.info().annotations.push({
        type: "project-key",
        description: `playground x-blocks-key is the project's: ${anonymousHeaders["x-blocks-key"] === projectKey}`,
      });
      anonymousHeaders["x-blocks-key"] = projectKey;

      // The gateway serves the new list field once the publish has reached it.
      await expect
        .poll(
          async () => {
            const body = await asRoot(`{ ${listField} { totalCount } }`);
            return list(body)?.totalCount ?? null;
          },
          { timeout: 120_000, intervals: [2_000, 5_000] },
        )
        .toBe(0);
    });

    await test.step("Fixture 3: insert a, b and c as root; open the anonymous context", async () => {
      const rows = [
        { Title: "a", Secret: "s-alpha" },
        { Title: "b", Secret: "s-beta" },
        { Title: "c", Secret: "s-gamma" },
      ];
      const mutation = rows
        .map(
          (row, i) =>
            `r${i}: insert${schema}(input: { Title: "${row.Title}", Secret: "${row.Secret}" }) { acknowledged itemId }`,
        )
        .join(" ");
      const body = await asRoot(`mutation { ${mutation} }`);
      expect(body.errors).toBeUndefined();
      rows.forEach((row, i) => {
        const result = body.data?.[`r${i}`] as { acknowledged: boolean; itemId: string };
        expect(result.acknowledged).toBe(true);
        ids.set(row.Title, result.itemId);
      });

      // D10: no token and no cookies; only the x-* headers.
      anonymous = await playwright.request.newContext({
        storageState: { cookies: [], origins: [] },
      });
    });

    await test.step("Step 1: precondition, the anonymous caller sees Secret masked (H10)", async () => {
      const body = await asAnonymous(
        `{ ${listField} { items { ItemId Title Secret } totalCount } }`,
      );
      expect(body.errors).toBeUndefined();
      const result = list(body)!;
      expect(result.totalCount).toBe(3);
      expect(result.items).toHaveLength(3);
      // A non-null Secret means the caller is not restricted, so the rest would prove nothing.
      for (const item of result.items)
        expect(item.Secret, "Secret masked for the anonymous caller").toBeNull();
    });

    await test.step("Step 2: where on Secret is refused, no items and no totalCount (H1, C1, C3, C5)", async () => {
      const body = await asAnonymous(
        `{ ${listField}(where: { Secret: { startsWith: "s-a" } }) { items { ItemId } totalCount } }`,
      );
      expectRefused(body, FIELD_REFUSAL, "H1");
    });

    await test.step("Step 3: order on Secret is refused (H2)", async () => {
      const body = await asAnonymous(
        `{ ${listField}(order: [{ field: "Secret", direction: DESC }]) { items { ItemId } } }`,
      );
      expectRefused(body, FIELD_REFUSAL, "H2");
    });

    await test.step("Step 4: Secret inside an or is refused (H3)", async () => {
      const body = await asAnonymous(
        `{ ${listField}(where: { or: [{ Title: { eq: "a" } }, { Secret: { eq: "s-beta" } }] }) { items { ItemId } } }`,
      );
      expectRefused(body, FIELD_REFUSAL, "H3");
    });

    await test.step("Step 5: a where on Title works as before (H5)", async () => {
      const body = await asAnonymous(
        `{ ${listField}(where: { Title: { eq: "b" } }) { items { ItemId } totalCount } }`,
      );
      expect(body.errors).toBeUndefined();
      const result = list(body)!;
      expect(result.items.map((item) => item.ItemId)).toEqual([ids.get("b")]);
      expect(result.totalCount).toBe(1);
    });

    await test.step("Step 6: a legacy input.filter on Secret is refused (C6, D8 (c))", async () => {
      const filter = JSON.stringify(JSON.stringify({ Secret: "s-alpha" }));
      const body = await asAnonymous(
        `{ ${listField}(input: { filter: ${filter} }) { items { ItemId } } }`,
      );
      expectRefused(body, argumentRefusal("input.filter"), "C6");
    });

    await test.step("Step 7: the by-id legacy filter works as before (H7)", async () => {
      const filter = JSON.stringify(JSON.stringify({ ItemId: ids.get("a") }));
      const body = await asAnonymous(
        `{ ${listField}(input: { filter: ${filter} }) { items { ItemId } } }`,
      );
      expect(body.errors).toBeUndefined();
      expect(list(body)!.items.map((item) => item.ItemId)).toEqual([ids.get("a")]);
    });

    await test.step("Step 8: any legacy input.sort is refused (C7)", async () => {
      const sort = JSON.stringify(JSON.stringify({ Title: 1 }));
      const body = await asAnonymous(
        `{ ${listField}(input: { sort: ${sort} }) { items { ItemId } } }`,
      );
      expectRefused(body, argumentRefusal("input.sort"), "C7");
    });

    await test.step("Step 9: updateMany and deleteMany by Secret are refused and change nothing (H4, C11)", async () => {
      const update = await asAnonymous(
        `mutation { updateMany${schema}(where: { Secret: { eq: "s-alpha" } }, input: { Title: "changed" }) { acknowledged totalImpactedData } }`,
      );
      expect(update.errors?.[0]?.extensions?.code, "H4: updateMany").toBe("FORBIDDEN");
      expect(update.errors?.[0]?.message).toBe(FIELD_REFUSAL);
      const remove = await asAnonymous(
        `mutation { deleteMany${schema}(where: { Secret: { eq: "s-beta" } }) { acknowledged totalImpactedData } }`,
      );
      expect(remove.errors?.[0]?.extensions?.code, "C11: deleteMany").toBe("FORBIDDEN");
      expect(remove.errors?.[0]?.message).toBe(FIELD_REFUSAL);

      const after = await asRoot(`{ ${listField} { items { Title } totalCount } }`);
      expect(after.errors).toBeUndefined();
      expect(list(after)!.totalCount).toBe(3);
      expect(
        list(after)!
          .items.map((item) => item.Title)
          .sort(),
      ).toEqual(["a", "b", "c"]);
    });

    await test.step("Step 10: REST refuses the same where with the same message (H11, H12)", async () => {
      const response = await anonymous!.post(`${origin}/api/data/gateway/${schema}:query`, {
        headers: anonymousHeaders,
        data: { where: { Secret: { eq: "s-alpha" } } },
        failOnStatusCode: false,
      });
      expect(response.status()).toBe(403);
      const problem = (await response.json()) as { code?: string; detail?: string };
      expect(problem.code).toBe("FORBIDDEN");
      expect(problem.detail).toBe(FIELD_REFUSAL);
    });

    await test.step("Step 11: the root caller still filters on Secret and reads it (H6)", async () => {
      const body = await asRoot(
        `{ ${listField}(where: { Secret: { startsWith: "s-a" } }) { items { ItemId Secret } } }`,
      );
      expect(body.errors).toBeUndefined();
      expect(list(body)!.items).toEqual([{ ItemId: ids.get("a"), Secret: "s-alpha" }]);
    });
  });
});
