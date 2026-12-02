import { BATCH_PATH } from "@/modules/data/data-gateway/rest/path-guard";
import type { RestMethod } from "@/modules/data/data-gateway/rest/request-templates";
import { parseGatewayRoute } from "@/modules/data/data-gateway/rest/route-segments";

export const MOCK_DATA_TAG = "mock-data";

type JsonObject = Record<string, unknown>;

const isPlainObject = (value: unknown): value is JsonObject =>
  typeof value === "object" && value !== null && !Array.isArray(value);

type TaggedRoute = "single" | "many" | "batch" | null;

/** Matched as the server routes (decoded, verb exact); a segment that does not decode never matches. */
const taggedRoute = (method: RestMethod, path: string): TaggedRoute => {
  if (method === "POST" && path === BATCH_PATH) return "batch";
  const route = method === "POST" ? parseGatewayRoute(path) : null;
  if (!route || route.id !== undefined) return null;
  if (route.verb === undefined) return "single";
  return route.verb === "insertMany" ? "many" : null;
};

/**
 * Routes whose records the playground tags so Clean test data can find them: inserts only, `POST /{entity}`,
 * `POST /{entity}:insertMany` and the `insert` operations of `POST :batch`. Not `PUT`, nor a batch `upsert` (spec
 * §4.3): an upsert can replace a real record, which Clean test data would then delete. `path` has no query string.
 */
export function isMockTaggedRoute(method: RestMethod, path: string): boolean {
  return taggedRoute(method, path) !== null;
}

const withTag = (record: JsonObject): JsonObject => {
  const tags = Array.isArray(record.Tags) ? record.Tags : [];
  return { ...record, Tags: tags.includes(MOCK_DATA_TAG) ? [...tags] : [...tags, MOCK_DATA_TAG] };
};

const tagRecords = (records: unknown[]): unknown[] =>
  records.map((item) => (isPlainObject(item) ? withTag(item) : item));

/** Each `insert` operation's input: one record or an array of them. Other operations are left as they are. */
function tagBatch(body: JsonObject): JsonObject {
  const { operations } = body;
  if (!Array.isArray(operations)) return body;
  let changed = false;
  const tagged = operations.map((operation) => {
    if (!isPlainObject(operation) || operation.op !== "insert") return operation;
    const { input } = operation;
    if (Array.isArray(input)) {
      changed = true;
      return { ...operation, input: tagRecords(input) };
    }
    if (!isPlainObject(input)) return operation;
    changed = true;
    return { ...operation, input: withTag(input) };
  });
  return changed ? { ...body, operations: tagged } : body;
}

/**
 * Adds the mock-data tag to the record(s) of a tagged route. Returns new values and never mutates `body`; a batch with
 * no insert to tag comes back as the same value.
 */
export function tagMockData(method: RestMethod, path: string, body: unknown): unknown {
  const route = taggedRoute(method, path);
  if (route === "many" && Array.isArray(body)) return tagRecords(body);
  if (route === "single" && isPlainObject(body)) return withTag(body);
  if (route === "batch" && isPlainObject(body)) return tagBatch(body);
  return body;
}
