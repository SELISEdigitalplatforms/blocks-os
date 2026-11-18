import { describe, expect, it, vi } from "vitest";
import { mockHttpClientFactory } from "@/test-utils/__mocks__";
import { http } from "@/modules/data/lib/http";
import { SCHEMA_ENDPOINTS } from "@/modules/data/data-gateway/constants/endpoint.constant";
import { configurationService } from "@/modules/data/data-gateway/services/configuration.service";

vi.mock("@/modules/data/lib/http", () => mockHttpClientFactory());

/** The target picker's schemas (validation and access rules plan, section 8). */
describe("configurationService.getReferenceTargets", () => {
  it("searches by keyword", async () => {
    await configurationService.getReferenceTargets("cust");
    expect(http.get).toHaveBeenLastCalledWith(`${SCHEMA_ENDPOINTS.REFERENCE_TARGETS}?keyword=cust`);
  });

  it("asks for one schema by its exact name, which a capped search could miss", async () => {
    await configurationService.getReferenceTargets("", "User");
    expect(http.get).toHaveBeenLastCalledWith(`${SCHEMA_ENDPOINTS.REFERENCE_TARGETS}?keyword=&schemaName=User`);
  });
});
