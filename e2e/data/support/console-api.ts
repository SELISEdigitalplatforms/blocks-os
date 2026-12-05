import { expect, type APIResponse, type Page } from "@playwright/test";
import { openDataGateway } from "./open-data-gateway";

/**
 * Calls to the console's own Api with the signed-in console's credentials, for fixtures only. Adapted from
 * e2e/logic/support/console-api.ts: the session cookie, any authorization header and the tenant key the page sent
 * on its own `/api/data/schemas` request, plus Origin/Referer. The console session is impersonated, so these calls
 * bypass row and column rules. No header value is ever printed.
 */
export type ConsoleApi = {
  origin: string;
  /** The shared project's tenant key (x-blocks-key). */
  blocksKey: string;
  get: (path: string) => Promise<APIResponse>;
  post: (path: string, data: unknown) => Promise<APIResponse>;
  patch: (path: string, data: unknown) => Promise<APIResponse>;
};

/** Opens the Data Gateway page of the shared project and builds a ConsoleApi from its schema-list request. */
export async function signedInConsoleApi(page: Page): Promise<ConsoleApi> {
  const request = page.waitForRequest(
    (req) =>
      /\/api\/data\/schemas(?:$|\?)/.test(new URL(req.url()).pathname + new URL(req.url()).search),
    { timeout: 60_000 },
  );
  await openDataGateway(page);
  const sentRequest = await request;
  const sent = await sentRequest.allHeaders();
  const origin = new URL(sentRequest.url()).origin;
  const headers: Record<string, string> = Object.fromEntries(
    Object.entries(sent).filter(([name]) =>
      ["cookie", "authorization", "x-blocks-key"].includes(name.toLowerCase()),
    ),
  );
  headers.origin = origin;
  headers.referer = `${origin}/`;
  const blocksKey =
    Object.entries(headers).find(([name]) => name.toLowerCase() === "x-blocks-key")?.[1] ?? "";
  expect(blocksKey, "the console sends a tenant key").not.toBe("");

  const options = (data?: unknown) => ({ headers, data, failOnStatusCode: false });
  return {
    origin,
    blocksKey,
    get: (path) => page.request.get(`${origin}${path}`, options()),
    post: (path, data) => page.request.post(`${origin}${path}`, options(data)),
    patch: (path, data) => page.request.patch(`${origin}${path}`, options(data)),
  };
}
