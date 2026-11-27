// Fixtures for the Data Action REST mode spec (blocks-os-net-react#47 §10,
// tests/03-workflow/data-action-rest.spec.ts).
//
// Fixture 1: the entity schema `E2eRestNode` (one String field `Title`) in the shared project, created
// through Data › Data Gateway when missing and then reused (never deleted: the spec keeps it).
// Fixture 2: an import file with no trigger, so "Execute Step" on the last node runs its whole ancestry
// directly (StepExecuteWithoutTriggerAsync) as the signed-in user, which gives Blocks Authentication a
// delegated token. Same file shape as support/filter-fixtures.ts.

import { expect, type Page } from "@playwright/test";
import { signedInConsoleApi } from "./console-api";
import type { ImportEdge, ImportNode, WorkflowImportFile } from "./filter-fixtures";

export const REST_ENTITY = "E2eRestNode";
export const REST_FIELD = "Title";

export const REST_NODE_NAMES = {
  seed: "Seed",
  insert: "REST insert",
  get: "REST get",
  list: "REST list",
  softDelete: "REST soft delete",
  emptyWhere: "REST empty where",
  guidedLegacy: "Guided legacy",
} as const;

const singleHandle = () => ({
  sources: [{ key: "source", label: "" }],
  targets: [{ key: "target", label: "" }],
});

const edge = (source: string, target: string): ImportEdge => ({
  id: `xy-edge__${source}-${target}`,
  source,
  target,
  sourceHandle: "source",
  targetHandle: "target",
});

/** The node library defaults of a Data Action (client node-schema-action-dataAction-v1.ts `defaults`). */
const dataActionDefaults = (): Record<string, unknown> => ({
  requestMode: "graphql",
  rawQueryMode: true,
  rawQuery: "",
  restMethod: "GET",
  restPath: "",
  restQueryParams: {},
  restBody: "",
  actionType: "getData",
  collectionName_composite: "",
  collectionName: "",
  schemaName: "",
  authenticationType: "",
  clientId: "",
  filter: {},
  fieldMapping: {},
  getFields: [],
  schemaFields: [],
});

const restNode = (
  id: string,
  name: string,
  x: number,
  rest: { method: string; path: string; params?: Record<string, string>; body?: string },
): ImportNode => ({
  id,
  name,
  category: "action",
  type: "dataAction",
  version: "v1",
  position: { x, y: 0 },
  handle: singleHandle(),
  parameters: {
    ...dataActionDefaults(),
    requestMode: "rest",
    rawQueryMode: true,
    authenticationType: "blocksAuthentication",
    restMethod: rest.method,
    restPath: rest.path,
    restQueryParams: rest.params ?? {},
    restBody: rest.body ?? "",
  },
  settings: {},
  pinData: null,
});

const IDS = {
  seed: "e2erestseed000000000000000001",
  insert: "e2erestinsert0000000000000001",
  get: "e2erestget00000000000000000001",
  list: "e2erestlist0000000000000000001",
  softDelete: "e2erestsoftdelete000000000001",
  emptyWhere: "e2erestemptywhere000000000001",
  guidedLegacy: "e2erestguidedlegacy0000000001",
};

/**
 * §10 Fixture 2: Seed → REST insert → REST get → REST list → REST soft delete → REST empty where, plus an
 * unconnected Guided legacy node (rawQueryMode false, actionType getData, no requestMode).
 *
 * DECIDED (ticket state `note_on_node_expression`): §10 writes `{{$node["REST insert"].json.itemId}}`, but the
 * server resolves `$node` only as `$node["Name"].json.output.<path>` (NodeExecutorBase.SelectNodeReference),
 * which is also what the inspector's expression picker inserts; so the soft delete uses `.json.output.itemId`.
 */
export function dataActionRestWorkflowFile(name: string, seedTitle: string): WorkflowImportFile {
  const guidedParameters: Record<string, unknown> = { ...dataActionDefaults() };
  delete guidedParameters.requestMode;
  guidedParameters.rawQueryMode = false;
  guidedParameters.actionType = "getData";

  return {
    name,
    settings: {},
    nodes: [
      {
        id: IDS.seed,
        name: REST_NODE_NAMES.seed,
        category: "transform",
        type: "code",
        version: "v1",
        position: { x: 0, y: 0 },
        handle: singleHandle(),
        parameters: {
          mode: "all",
          language: "js",
          script: `return [{ title: ${JSON.stringify(seedTitle)} }];\n`,
        },
        settings: {},
        pinData: null,
      },
      restNode(IDS.insert, REST_NODE_NAMES.insert, 260, {
        method: "POST",
        path: `/${REST_ENTITY}`,
        body: `{"${REST_FIELD}": "{{$json.title}}"}`,
      }),
      restNode(IDS.get, REST_NODE_NAMES.get, 520, {
        method: "GET",
        path: `/${REST_ENTITY}/{{$json.itemId}}`,
      }),
      restNode(IDS.list, REST_NODE_NAMES.list, 780, {
        method: "GET",
        path: `/${REST_ENTITY}`,
        params: { pageNo: "1", pageSize: "5" },
      }),
      restNode(IDS.softDelete, REST_NODE_NAMES.softDelete, 1040, {
        method: "DELETE",
        path: `/${REST_ENTITY}/{{$node["${REST_NODE_NAMES.insert}"].json.output.itemId}}`,
      }),
      restNode(IDS.emptyWhere, REST_NODE_NAMES.emptyWhere, 1300, {
        method: "POST",
        path: `/${REST_ENTITY}:deleteMany`,
        body: `{"where": {}}`,
      }),
      {
        id: IDS.guidedLegacy,
        name: REST_NODE_NAMES.guidedLegacy,
        category: "action",
        type: "dataAction",
        version: "v1",
        position: { x: 650, y: 260 },
        handle: singleHandle(),
        parameters: guidedParameters,
        settings: {},
        pinData: null,
      },
    ],
    edges: [
      edge(IDS.seed, IDS.insert),
      edge(IDS.insert, IDS.get),
      edge(IDS.get, IDS.list),
      edge(IDS.list, IDS.softDelete),
      edge(IDS.softDelete, IDS.emptyWhere),
    ],
  };
}

type SchemaSummary = { id?: string; itemId?: string; schemaName?: string };
type SchemaDetails = { id: string; fields?: { name: string }[] };

const gatewayListPath = `/api/data/gateway/${REST_ENTITY}`;

/**
 * §10 Fixture 1: the entity schema `E2eRestNode` with one String field `Title`, created when missing and reused
 * otherwise; then the REST list (the playground's `GET /E2eRestNode`, `${origin}/api/data/gateway/...`) is polled
 * until it answers 200, up to 2 minutes.
 *
 * DECIDED: §10 says "through Data › Data Gateway (steps as in e2e/data data-gateway-flow)". That data spec still
 * targets the old standalone console and has not run on the merged one yet, so the fixture makes the same calls
 * the Data Gateway page makes (schemas/info, schemas/fields, schema-configurations/reload = Publish) with the
 * signed-in console's own session (support/console-api.ts). The feature under test is the workflow node, not
 * the Data Gateway page, and the schema is kept for later runs (§10 Cleanup).
 */
export async function ensureRestEntitySchema(page: Page): Promise<void> {
  const api = await signedInConsoleApi(page);

  const listResponse = await api.get(
    `/api/data/schemas?Keyword=${REST_ENTITY}&PageSize=50&PageNo=1&SortDescending=true&SortBy=CreatedDate&SchemaType=1`,
  );
  expect(listResponse.ok(), `schema list answered HTTP ${listResponse.status()}`).toBeTruthy();
  const list = (await listResponse.json()) as { data?: { items?: SchemaSummary[] } };
  let schemaId =
    list.data?.items?.find((item) => item.schemaName === REST_ENTITY)?.id ??
    list.data?.items?.find((item) => item.schemaName === REST_ENTITY)?.itemId ??
    "";
  let changed = false;

  if (!schemaId) {
    const created = await api.post("/api/data/schemas/info", {
      schemaName: REST_ENTITY,
      collectionName: `${REST_ENTITY}s`,
      schemaType: 1,
      projectKey: api.blocksKey,
    });
    expect(created.ok(), `schemas/info answered HTTP ${created.status()}`).toBeTruthy();
    const body = (await created.json()) as { isSuccess?: boolean; data?: { itemId?: string } };
    expect(body.isSuccess, `schemas/info: ${JSON.stringify(body)}`).toBe(true);
    schemaId = body.data?.itemId ?? "";
    expect(schemaId, "the new schema has an id").not.toBe("");
    changed = true;
  }

  const detailsResponse = await api.get(
    `/api/data/schemas/get-by-id?id=${encodeURIComponent(schemaId)}`,
  );
  expect(
    detailsResponse.ok(),
    `schema details answered HTTP ${detailsResponse.status()}`,
  ).toBeTruthy();
  const details = ((await detailsResponse.json()) as { data?: SchemaDetails }).data;
  if (!details?.fields?.some((field) => field.name === REST_FIELD)) {
    const saved = await api.post("/api/data/schemas/fields", {
      schemaDefinitionItemId: schemaId,
      fields: [{ name: REST_FIELD, type: "String", isArray: false }],
      deletableFieldNames: [],
      projectKey: api.blocksKey,
    });
    expect(saved.ok(), `schemas/fields answered HTTP ${saved.status()}`).toBeTruthy();
    const body = (await saved.json()) as { isSuccess?: boolean };
    expect(body.isSuccess, `schemas/fields: ${JSON.stringify(body)}`).toBe(true);
    changed = true;
  }

  const listStatus = async () => (await api.get(`${gatewayListPath}?pageNo=1&pageSize=1`)).status();
  if (changed || (await listStatus()) !== 200) {
    const published = await api.post("/api/data/schema-configurations/reload", {});
    expect(published.ok(), `Publish answered HTTP ${published.status()}`).toBeTruthy();
  }
  await expect
    .poll(listStatus, {
      timeout: 120_000,
      intervals: [2_000, 5_000],
      message: `GET /${REST_ENTITY} answers 200 after Publish`,
    })
    .toBe(200);
}
