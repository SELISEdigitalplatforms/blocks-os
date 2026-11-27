import { expect, type APIResponse, type Page } from "@playwright/test";
import { readLogicProject } from "./logic-project";
import { e2eBaseUrl } from "./env";

/**
 * Calls to the console's own Api with the signed-in console's credentials, for fixtures only (as
 * tests/05-api/api-paths-without-500.spec.ts does): the session cookie, the tenant key and Origin/Referer the
 * browser sent on a real request of the page. No bearer token is ever read or printed.
 */
export type ConsoleApi = {
  origin: string;
  /** The project's tenant key (x-blocks-key), also the `projectKey` of Data's schema payloads. */
  blocksKey: string;
  get: (path: string) => Promise<APIResponse>;
  post: (path: string, data: unknown) => Promise<APIResponse>;
  put: (path: string, data: unknown) => Promise<APIResponse>;
  postMultipart: (
    path: string,
    multipart: Record<string, string | { name: string; mimeType: string; buffer: Buffer }>,
  ) => Promise<APIResponse>;
};

/** The shared project's base path, e.g. `https://host/app/<itemId>`. */
export function sharedProjectBase(): string {
  const fixture = readLogicProject();
  if (!fixture?.itemId)
    throw new Error("Missing fixtures/logic-project.json — run logic-setup first");
  return `${e2eBaseUrl()}/app/${fixture.itemId}`;
}

/**
 * Open a page of the shared project that calls `pathPattern` and build a ConsoleApi from the headers of
 * that request (default: the Data Gateway page and its schema list, `/api/data/schemas`).
 */
export async function signedInConsoleApi(
  page: Page,
  options: { route?: string; pathPattern?: RegExp } = {},
): Promise<ConsoleApi> {
  const route = options.route ?? "data-gateway";
  const pathPattern = options.pathPattern ?? /\/api\/data\/schemas(?:$|\?)/;
  const request = page.waitForRequest(
    (req) => pathPattern.test(new URL(req.url()).pathname + new URL(req.url()).search),
    { timeout: 60_000 },
  );
  await page.goto(`${sharedProjectBase()}/${route}`, { waitUntil: "domcontentloaded" });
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

  return {
    origin,
    blocksKey,
    get: (path) => page.request.get(`${origin}${path}`, { headers }),
    post: (path, data) => page.request.post(`${origin}${path}`, { headers, data }),
    put: (path, data) => page.request.put(`${origin}${path}`, { headers, data }),
    postMultipart: (path, multipart) =>
      page.request.post(`${origin}${path}`, { headers, multipart }),
  };
}
