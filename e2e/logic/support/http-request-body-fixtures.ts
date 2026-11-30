// Fixtures for the HTTP Request body types spec (blocks-os-net-react#54 §10,
// tests/03-workflow/http-request-bodies.spec.ts). Same import file shape as support/filter-fixtures.ts.
//
// - Workflow B (echo): Webhook trigger (Standard format, respond after the last node with its first item) →
//   Set Field that returns the incoming item unchanged ({ body, files, contentType, headers, query }).
//   B's trigger uses Blocks Authentication, so the HTTP node's delegated token makes B's caller authenticated
//   and B accepts files (WebhookIntake.ReadStandardAsync: files only when the caller has a user id; a trigger
//   with authType "none" never builds a caller, WorkflowExecutionService.AuthorizeWebhookCallerAsync).
// - Workflow B open: the same echo with authType "none", for step 7's caller-less request (see the spec).
// - Workflow A: a pinned Webhook "Seed" (one item) → one HTTP Request node per §10 case, each run with
//   Execute Step as the signed-in user, so Blocks Authentication sends the run's delegated token. The seed is
//   needed: the HTTP node sends one request per input item (IterationCount = input items), so a node with no
//   input sends nothing and its step completes with no output (http54-r4).
// - Workflow C: Schedule trigger every minute → HTTP Request to B open's production URL, Authentication None,
//   `Content-Type: text/plain`, Binary file body (§10 step 7, caller-less run in the Worker).

import type { ImportEdge, ImportNode, WorkflowImportFile } from "./filter-fixtures";

/** `e2e-a.txt`: 11 bytes of known text. */
export const FILE_A = {
  name: "e2e-a.txt",
  mimeType: "text/plain",
  buffer: Buffer.from("hello e2e-a", "utf8"),
};

/** `e2e-b.png`: a valid 1×1 PNG of known size. */
export const FILE_B = {
  name: "e2e-b.png",
  mimeType: "image/png",
  buffer: Buffer.from(
    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==",
    "base64",
  ),
};

export const ECHO_NODE_NAMES = { webhook: "Echo Webhook", setField: "Echo Set Field" } as const;

export const HTTP_NODE_NAMES = {
  multipart: "HTTP Multipart",
  binaryFile: "HTTP Binary file",
  binaryBase64: "HTTP Binary base64",
  form: "HTTP Form",
  text: "HTTP Text",
  missingFile: "HTTP Missing file",
  elevenFiles: "HTTP Eleven files",
  badBase64: "HTTP Bad base64",
  legacy: "HTTP Legacy v1",
} as const;

export const SCHEDULE_NODE_NAMES = {
  schedule: "Every minute",
  http: "HTTP Service principal",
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

const ECHO_IDS = {
  webhook: "e2eechowebhook000000000000001",
  setField: "e2eechosetfield00000000000001",
};

/** Workflow B: the echo endpoint. */
export function echoWorkflowFile(
  name: string,
  authType: "blocksAuthentication" | "none" = "blocksAuthentication",
): WorkflowImportFile {
  return {
    name,
    settings: {},
    nodes: [
      {
        id: ECHO_IDS.webhook,
        name: ECHO_NODE_NAMES.webhook,
        category: "trigger",
        type: "webhook",
        version: "v1",
        position: { x: 0, y: 0 },
        handle: { sources: [{ key: "source", label: "" }], targets: [] },
        parameters: {
          httpMethod: "POST",
          authType,
          requestFormat: "standard",
          httpResponseMode: "last",
          httpResponseData: "first",
          organizationId: "",
          roles: { operator: "all", values: [] },
          permissions: { operator: "any", values: [] },
          authorizationMode: "RolesOnly",
          path: ECHO_IDS.webhook,
        },
        settings: {},
        pinData: null,
      },
      {
        id: ECHO_IDS.setField,
        name: ECHO_NODE_NAMES.setField,
        category: "transform",
        type: "setfield",
        version: "v1",
        position: { x: 260, y: 0 },
        handle: singleHandle(),
        parameters: {
          mode: "manual_mapping",
          manualMappingFields: [],
          includeOtherFields: true,
          otherFieldsMode: "all",
          includedFields: "",
          excludeFields: "",
        },
        settings: {},
        pinData: null,
      },
    ],
    edges: [edge(ECHO_IDS.webhook, ECHO_IDS.setField)],
  };
}

type HttpBody = { bodyContentType: string; body: unknown };

const httpNode = (
  id: string,
  name: string,
  x: number,
  y: number,
  url: string,
  body: HttpBody,
  options: { authenticationType?: string; headers?: Record<string, string> } = {},
): ImportNode => ({
  id,
  name,
  category: "action",
  type: "httpRequest",
  version: "v1",
  position: { x, y },
  handle: singleHandle(),
  parameters: {
    httpMethod: "POST",
    url,
    haveQueryParameters: false,
    queryParameters: {},
    haveHeaders: Boolean(options.headers),
    headers: options.headers ?? {},
    authenticationType: options.authenticationType ?? "blocksAuthentication",
    clientId: "",
    havebody: true,
    ...body,
  },
  settings: {},
  pinData: null,
});

/**
 * The webhook URL the inspector shows (`<public host>/logic/v4/Workflow/webhook[-test]/<workflow>/<node>`) takes its
 * tenant from this header (WorkflowController WebhookByHeader / TestWebhookByHeader); without it the public
 * gateway answers 400 "x-blocks-key header is required" (http54-r5). So every request to B carries B's tenant in it.
 */
export const TENANT_HEADER = "x-blocks-key";

export const SEED_NODE_NAME = "Seed";
const SEED_ID = "e2ehttpseed000000000000000001";
const caseId = (index: number) => `e2ehttpcase${String(index + 1).padStart(18, "0")}`;

/** The §10 cases of workflow A, keyed by node name, for B's URL and the two fixture file ids. */
export function httpCasesWorkflowFile(
  name: string,
  echoUrl: string,
  fileIds: { a: string; b: string },
  tenantKey: string,
): WorkflowImportFile {
  const elevenIds = JSON.stringify(Array.from({ length: 11 }, (_, i) => `e2e-missing-${i + 1}`));
  const cases: [keyof typeof HTTP_NODE_NAMES, HttpBody][] = [
    [
      "multipart",
      {
        bodyContentType: "multipart",
        body: [
          { key: "title", type: "text", value: "Q3" },
          { key: "doc", type: "file", value: fileIds.a },
          { key: "pics", type: "file", value: JSON.stringify([fileIds.a, fileIds.b]) },
        ],
      },
    ],
    ["binaryFile", { bodyContentType: "binary", body: fileIds.b }],
    ["binaryBase64", { bodyContentType: "binaryBase64", body: "data:text/plain;base64,aGVsbG8=" }],
    ["form", { bodyContentType: "formUrlEncoded", body: { q: "a b&c" } }],
    ["text", { bodyContentType: "text", body: "hello" }],
    [
      "missingFile",
      { bodyContentType: "multipart", body: [{ key: "doc", type: "file", value: "missing-id" }] },
    ],
    [
      "elevenFiles",
      { bodyContentType: "multipart", body: [{ key: "docs", type: "file", value: elevenIds }] },
    ],
    ["badBase64", { bodyContentType: "binaryBase64", body: "@@@" }],
    // §10 step 8 / §7 example 5: a v1 node saved before #54 (no new keys, empty body type, JSON string body).
    ["legacy", { bodyContentType: "", body: '{"a":1}' }],
  ];
  return {
    name,
    settings: {},
    nodes: [
      {
        id: SEED_ID,
        name: SEED_NODE_NAME,
        category: "trigger",
        type: "webhook",
        version: "v1",
        position: { x: -320, y: 200 },
        handle: { sources: [{ key: "source", label: "" }], targets: [] },
        parameters: {
          httpMethod: "POST",
          authType: "none",
          httpResponseMode: "immediate",
          httpResponseData: "all",
          organizationId: "",
          roles: { operator: "all", values: [] },
          permissions: { operator: "any", values: [] },
          authorizationMode: "RolesOnly",
          path: SEED_ID,
        },
        settings: {},
        // One pinned item: a step test runs from it without listening (StepExecuteAsync, pin data wins).
        // ImportNode only types the `null` the other fixtures use; the import maps any array (pinData).
        pinData: [{ seed: 1 }] as unknown as null,
      },
      ...cases.map(([key, body], index) =>
        httpNode(
          caseId(index),
          HTTP_NODE_NAMES[key],
          (index % 3) * 300,
          Math.floor(index / 3) * 200,
          echoUrl,
          body,
          { headers: { [TENANT_HEADER]: tenantKey } },
        ),
      ),
    ],
    edges: cases.map((_, index) => edge(SEED_ID, caseId(index))),
  };
}

/** Workflow C (§10 step 7): Schedule every minute → HTTP Request (None, Content-Type text/plain, Binary file). */
export function scheduledBinaryWorkflowFile(
  name: string,
  echoProductionUrl: string,
  fileIdA: string,
  tenantKey: string,
): WorkflowImportFile {
  const ids = { schedule: "e2eschedtrigger00000000000001", http: "e2eschedhttp00000000000000001" };
  return {
    name,
    settings: {},
    nodes: [
      {
        id: ids.schedule,
        name: SCHEDULE_NODE_NAMES.schedule,
        category: "trigger",
        type: "schedule",
        version: "v1",
        position: { x: 0, y: 0 },
        handle: { sources: [{ key: "source", label: "" }], targets: [] },
        // An import skips the editor's transform, so the cron it would generate is stamped here
        // (node-schema-trigger-schedule-v1.ts: minutes → `*/<n> * * * *`).
        parameters: {
          triggerInterval: "minutes",
          minutesBetweenTriggers: 1,
          cronExpression: "*/1 * * * *",
        },
        settings: {},
        pinData: null,
      },
      httpNode(
        ids.http,
        SCHEDULE_NODE_NAMES.http,
        260,
        0,
        echoProductionUrl,
        { bodyContentType: "binary", body: fileIdA },
        {
          authenticationType: "",
          headers: { "Content-Type": "text/plain", [TENANT_HEADER]: tenantKey },
        },
      ),
    ],
    edges: [edge(ids.schedule, ids.http)],
  };
}
