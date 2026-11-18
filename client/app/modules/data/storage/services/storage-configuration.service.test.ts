import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { mockHttpClientFactory } from "@/test-utils/__mocks__";
import { http } from "@/modules/data/lib/os-http";
import { STORAGE_CONFIG_ENDPOINTS } from "@/modules/data/storage/constants/endpoint.constant";
import { StorageConfiguration } from "@/modules/data/storage/services/storage-configuration.service";

vi.mock("@/modules/data/lib/os-http", () => mockHttpClientFactory());

describe("StorageConfiguration service", () => {
  const service = new StorageConfiguration();

  beforeEach(() => vi.clearAllMocks());
  afterEach(() => vi.unstubAllEnvs());

  it("reads the list from the os area (api.os), which owns storage configurations", () => {
    // Relative to the os client (base /api/os): the call is made as /api/os/Storage/Gets.
    expect(STORAGE_CONFIG_ENDPOINTS.GET_CONFIGS).toBe("/Storage/Gets");
  });

  it("gets normalizes the raw list from the API", async () => {
    vi.mocked(http.get).mockResolvedValue([
      { name: "a", storageStrategy: "Amazon" },
    ]);
    const result = await service.gets("proj-1");
    expect(http.get).toHaveBeenCalledWith(
      `${STORAGE_CONFIG_ENDPOINTS.GET_CONFIGS}?ProjectKey=proj-1`,
    );
    expect(Array.isArray(result)).toBe(true);
  });
});
