import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

// Deliberately does NOT mock the http module: the data console's calls must reach `/api/data/<the path the old data host
// served after /api>` (design 7.1), and its calls to os endpoints `/api/os/<path after /api>`.
const fetchMock = vi.fn();

const lastRaw = (): string => {
  const [input] = fetchMock.mock.calls.at(-1) as [string | URL | Request];
  return String(input instanceof Request ? input.url : input);
};
const lastUrl = (): URL => new URL(lastRaw(), window.location.origin);
const lastMethod = (): string => {
  const [input, init] = fetchMock.mock.calls.at(-1) as [string | URL | Request, RequestInit | undefined];
  return (input instanceof Request ? input.method : (init?.method ?? "GET")).toUpperCase();
};

describe("data console call urls", () => {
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

  it("gateway options: GET /api/data/gateway-options (was /api/gateway-options)", async () => {
    const { configurationService } = await import("@/modules/data/data-gateway/services/configuration.service");
    await configurationService.getDataServiceDetails();
    expect(lastMethod()).toBe("GET");
    expect(lastUrl().pathname).toBe("/api/data/gateway-options");
    expect(lastUrl().origin).toBe(window.location.origin);
  });

  it("schema list: GET /api/data/schemas (was /api/schemas)", async () => {
    const { configurationService } = await import("@/modules/data/data-gateway/services/configuration.service");
    await configurationService.getSchemaList({
      keyword: "",
      pageSize: 10,
      pageNo: 1,
      sortDescending: true,
      sortBy: "name",
      schemaType: "all",
    } as never);
    expect(lastUrl().pathname).toBe("/api/data/schemas");
    expect(lastUrl().searchParams.get("PageSize")).toBe("10");
  });

  it("schema reload: POST /api/data/schema-configurations/reload (was /api/schema-configurations/reload)", async () => {
    const { configurationService } = await import("@/modules/data/data-gateway/services/configuration.service");
    await configurationService.reloadSchemas();
    expect(lastMethod()).toBe("POST");
    expect(lastUrl().pathname).toBe("/api/data/schema-configurations/reload");
  });

  it("storage restore: POST /api/data/objects/restore-from-trash (was /api/objects/restore-from-trash)", async () => {
    const { dmsContentService } = await import("@/modules/data/storage/services/dms-content.service");
    await dmsContentService.restore("res-1");
    expect(lastMethod()).toBe("POST");
    expect(lastUrl().pathname).toBe("/api/data/objects/restore-from-trash");
  });

  it("storage directory read: GET /api/data/directory/get-directory (was /api/directory/get-directory)", async () => {
    const { dmsDirectoryService } = await import("@/modules/data/storage/services/dms-directory.service");
    await dmsDirectoryService.getDirectory("dir-1");
    expect(lastMethod()).toBe("GET");
    expect(lastUrl().pathname).toBe("/api/data/directory/get-directory");
  });

  it("service logs go to os: POST /api/os/Log/GetLogs (was /api/Log/GetLogs on the data host)", async () => {
    const { LogService } = await import("@/modules/data/service-logs/services/log-service");
    await new LogService().getLogs({} as never);
    expect(lastMethod()).toBe("POST");
    expect(lastUrl().pathname).toBe("/api/os/Log/GetLogs");
  });
});
