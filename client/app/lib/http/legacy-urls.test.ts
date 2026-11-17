import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

// Deliberately does NOT mock the http module: existing os calls must keep their URLs byte for byte
// (the Api rewrites /api/<path> to /api/os/<path>).
const fetchMock = vi.fn();

const lastRaw = (): string => {
  const [input] = fetchMock.mock.calls.at(-1) as [string | URL | Request];
  return String(input instanceof Request ? input.url : input);
};
const lastUrl = (): URL => new URL(lastRaw(), window.location.origin);

describe("legacy os call urls are unchanged", () => {
  beforeEach(() => {
    vi.resetModules();
    fetchMock.mockReset();
    fetchMock.mockImplementation(
      async () =>
        new Response(JSON.stringify({}), {
          status: 200,
          headers: { "content-type": "application/json" },
        }),
    );
    vi.stubGlobal("fetch", fetchMock);
  });

  afterEach(() => vi.unstubAllGlobals());

  it("secrets.service save posts to /api/Secrets/Save", async () => {
    const { secretsService } = await import("@/services/secrets.service");
    await secretsService.save({ secretKey: "k", keyValuePairs: {} });
    expect(lastUrl().pathname).toBe("/api/Secrets/Save");
    expect(lastUrl().origin).toBe(window.location.origin);
  });

  it("data-access.service getSchemas gets /api/PlatformDataAccess/Schemas", async () => {
    const { platformDataAccessService } = await import(
      "@/cross-modules/idp/data-access/data-access.service"
    );
    await platformDataAccessService.getSchemas();
    expect(lastUrl().pathname).toBe("/api/PlatformDataAccess/Schemas");
  });

  it("an absoluteUrl call built from BLOCKS_OS_BASE_URL is sent as-is", async () => {
    const { projectService } = await import("@/services/project.service");
    const { PROJECT_ENDPOINTS } = await import("@blocks-identifier/constants/endpoint.constant");
    const { getRuntimeEnv } = await import("@/lib/runtime-env");
    await projectService.getProject();
    expect(lastRaw()).toBe(`${getRuntimeEnv("BLOCKS_OS_BASE_URL")}${PROJECT_ENDPOINTS.GET}`);
  });
});
