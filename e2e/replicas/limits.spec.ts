/**
 * Kestrel's request limits through the compose Api (real Program, real Kestrel, behind the proxy, which sets no limit
 * of its own). Api.Tests run on TestServer, which does not enforce Kestrel's body limits; LocalUploadRequestLimitTests
 * check the upload limits on a minimal Kestrel host, and this checks them on the whole Api: the data upload (101 MiB),
 * the logic webhook raise (51 MiB), the data REST cap (10 MiB) and the 30,000,000-byte default elsewhere.
 */
import {
  expect,
  request as playwrightRequest,
  test,
  type APIRequestContext,
} from "@playwright/test";
import http from "http";
import { authHeaders, bases, grant, mintToken, tenantId } from "./support";

const MiB = 1024 * 1024;
const upload = "/api/data/files/upload-file-to-local-storage";
let api: APIRequestContext;

test.beforeAll(async () => {
  const permissions = ["blocks-data::file::upload-file-to-local-storage"];
  grant(permissions);
  api = await playwrightRequest.newContext({
    baseURL: bases.proxy,
    extraHTTPHeaders: authHeaders(mintToken("replicas-limits", permissions)),
    timeout: 120_000,
  });
});

test.afterAll(async () => {
  await api.dispose();
});

const form = (bytes: number) => ({
  multipart: {
    file: {
      name: "replicas.bin",
      mimeType: "application/octet-stream",
      buffer: Buffer.alloc(bytes, 7),
    },
    ItemId: "",
    Name: "replicas.bin",
  },
});

test("a 100 MiB upload gets past Kestrel to the service", async () => {
  const response = await api.post(upload, form(100 * MiB));
  // The service answers (its own validation or success); Kestrel's limit is 101 MiB on this action.
  expect(response.status(), (await response.text()).slice(0, 300)).not.toBe(413);
});

test("a 102 MiB upload is refused with 413 and the upload error envelope", async () => {
  const response = await api.post(upload, form(102 * MiB));
  const body = await response.text();
  expect(response.status(), body.slice(0, 300)).toBe(413);
  expect(body).toContain("request_body_exceeds_maximum_allowed");
});

test("an action without its own limit keeps Kestrel's default (30,000,000 bytes)", async () => {
  const small = await api.post("/api/os/UserPreference/Save", {
    data: { Key: "sidebar-layout", Value: JSON.stringify({ pad: "x".repeat(1000) }) },
  });
  expect(small.status()).not.toBe(413);

  // Refused before it is read: asked with Expect: 100-continue, so the 413 is heard (see postExpectingContinue).
  for (const base of [bases.api1, bases.api2]) {
    const large = await postExpectingContinue(
      base,
      "/api/os/UserPreference/Save",
      { ...authHeaders(mintToken("replicas-limits", [])), "Content-Type": "application/json" },
      Buffer.alloc(31_000_000, 0x20),
    );
    expect(large.status, base).toBe(413);
  }
});

// ---- logic webhooks: the one route class where the Api raises Kestrel's limit (to 51 MiB) ----
// Old service, at the cut-off (feat/phase-5-6 no longer holds these files):
//   git show 001db596:import/blocks-logic/server/Api/Security/WebhookBodySizeLimit.cs (the raise)
//   git show 001db596:import/blocks-logic/server/Api/Program.cs ("Webhook routes accept up to 50 MiB", ahead of auth)
//   git show 001db596:import/blocks-logic/server/Workflow.DomainService/Services/WebhookIntakeSettings.cs
//     (RequestSizeLimitBytes = 50 MiB + 1 MiB)
// Api.Tests' LogicAreaTests checks the raise on TestServer, whose body-size feature never turns read-only; here the
// real Kestrel feature takes it in the real pipeline (legacy rewrite, forwarded headers, host-cookie bearer, routing).

const webhookForm = (bytes: number) => ({
  multipart: {
    field: "value",
    file: { name: "big.bin", mimeType: "application/octet-stream", buffer: Buffer.alloc(bytes, 1) },
  },
});

for (const path of [
  `/api/logic/Workflow/Webhook/${tenantId}/wf-replicas/hook-replicas`,
  // The old path: the legacy rewrite runs first, so the raise sees the area path.
  `/api/Workflow/Webhook/${tenantId}/wf-replicas/hook-replicas`,
]) {
  test(`a 40 MiB webhook is accepted: ${path}`, async () => {
    const response = await api.post(path, webhookForm(40 * MiB));
    // The workflow does not exist: the service answers 200 with its own status, after reading the whole request.
    expect(response.status(), (await response.text()).slice(0, 300)).toBe(200);
  });
}

// ---- data REST: the gateway's own 10 MiB cap (a resource filter that lowers Kestrel's limit) ----
// Old service, at the cut-off:
//   git show 001db596:import/blocks-data/server/DataGateway.Rest/RestLimits.cs (MaxRequestBodyBytes = 10485760)
//   git show 001db596:import/blocks-data/server/Api/Controllers/DataGateway/DataGatewayRestFilters.cs
//     (RestRequestSizeLimitAttribute, on DataGatewayController)

const restLimit = 10 * MiB;

/** A JSON document of exactly `bytes` bytes. */
const jsonOf = (bytes: number) => {
  const head = '{"pad":"';
  const tail = '"}';
  return Buffer.from(head + "x".repeat(bytes - head.length - tail.length) + tail);
};

test("a data REST body of exactly 10 MiB gets past the limit", async () => {
  const response = await api.post("/api/data/gateway/NoSuchEntity", {
    headers: { "Content-Type": "application/json" },
    data: jsonOf(restLimit),
  });
  // The gateway answers for the entity (no schema has it), not Kestrel for the size.
  expect(response.status(), (await response.text()).slice(0, 300)).not.toBe(413);
});

/**
 * POST with `Expect: 100-continue`, as curl and most HTTP clients send for a large body: the body goes only after the
 * server's 100 Continue, so a server that refuses it first is heard instead of cutting the upload off (EPIPE).
 */
function postExpectingContinue(
  base: string,
  path: string,
  headers: Record<string, string>,
  body: Buffer,
): Promise<{ status: number; contentType: string; body: string }> {
  return new Promise((resolve, reject) => {
    const request = http.request(`${base}${path}`, {
      method: "POST",
      headers: { ...headers, "Content-Length": String(body.length), Expect: "100-continue" },
    });
    request.on("continue", () => request.end(body));
    request.on("response", (response) => {
      const chunks: Buffer[] = [];
      response.on("data", (chunk: Buffer) => chunks.push(chunk));
      response.on("end", () =>
        resolve({
          status: response.statusCode ?? 0,
          contentType: String(response.headers["content-type"] ?? ""),
          body: Buffer.concat(chunks).toString("utf8"),
        }),
      );
    });
    request.on("error", reject);
    request.flushHeaders();
  });
}

// Asked of each replica directly. Kestrel refuses the body before reading it and closes the connection; a client that
// sends the body without waiting may get EPIPE, and nginx in front sometimes answers 502 instead of the 413 (the old
// data host had the same filter, so the same behaviour behind a proxy).
for (const [name, base] of [
  ["api-1", bases.api1],
  ["api-2", bases.api2],
] as const) {
  test(`a data REST body of 10 MiB + 1 byte is refused with 413 in the gateway's problem shape (${name})`, async () => {
    const response = await postExpectingContinue(
      base,
      "/api/data/gateway/NoSuchEntity",
      { ...authHeaders(mintToken("replicas-limits", [])), "Content-Type": "application/json" },
      jsonOf(restLimit + 1),
    );
    expect(response.status, response.body.slice(0, 300)).toBe(413);
    expect(response.contentType).toContain("application/problem+json");
    expect(response.body).toContain(`${restLimit} bytes`);
  });
}
