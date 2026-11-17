/**
 * Kestrel's request limits through the compose Api (real Program, real Kestrel, behind the proxy, which sets no limit
 * of its own). Api.Tests run on TestServer, which does not enforce Kestrel's body limits; LocalUploadRequestLimitTests
 * check the upload limits on a minimal Kestrel host, and this checks them on the whole Api.
 */
import {
  expect,
  request as playwrightRequest,
  test,
  type APIRequestContext,
} from "@playwright/test";
import { authHeaders, bases, grant, mintToken } from "./support";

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

  const large = await api.post("/api/os/UserPreference/Save", {
    headers: { "Content-Type": "application/json" },
    data: Buffer.alloc(31_000_000, 0x20),
  });
  expect(large.status()).toBe(413);
});
