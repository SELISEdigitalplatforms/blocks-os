import { beforeEach, describe, expect, it, vi } from "vitest";
import { mockHttpClientFactory } from "@/test-utils/__mocks__";
import { http } from "@/lib/http/http-client";
import EmailService from "./email.services";
import { MAIL_CONFIG_ENDPOINTS } from "../constants/endpoint.constant";

vi.mock("@/lib/http/http-client", () => mockHttpClientFactory());

describe("EmailService.setOrganizationDefaults", () => {
  const service = new EmailService();

  beforeEach(() => {
    vi.clearAllMocks();
  });

  it("posts the configuration with the ids to add and remove to Mail/SetOrganizationDefaults (H2)", async () => {
    vi.mocked(http.post).mockResolvedValue({ isSuccess: true, errors: null, itemId: "g2" });

    const result = await service.setOrganizationDefaults({
      configurationId: "g2",
      add: ["acme", "globex"],
      remove: ["initech"],
    });

    expect(MAIL_CONFIG_ENDPOINTS.SET_ORGANIZATION_DEFAULTS).toMatch(
      /\/api\/os\/Mail\/SetOrganizationDefaults$/,
    );
    expect(http.post).toHaveBeenCalledWith(
      MAIL_CONFIG_ENDPOINTS.SET_ORGANIZATION_DEFAULTS,
      { configurationId: "g2", add: ["acme", "globex"], remove: ["initech"] },
      undefined,
      { absoluteUrl: true },
    );
    expect(result).toEqual({ isSuccess: true, errors: null, itemId: "g2" });
  });

  it("reports a refusal with its errors and the requested id (C8)", async () => {
    const errors = { Add: "Some organizations were not found or are disabled" };
    vi.mocked(http.post).mockResolvedValue({ isSuccess: false, errors });

    const result = await service.setOrganizationDefaults({
      configurationId: "g2",
      add: ["umbrella"],
      remove: [],
    });

    expect(result).toEqual({ isSuccess: false, errors, itemId: "g2" });
  });

  it("treats an empty answer as a failure", async () => {
    vi.mocked(http.post).mockResolvedValue(undefined);

    const result = await service.setOrganizationDefaults({
      configurationId: "g2",
      add: [],
      remove: ["acme"],
    });

    expect(result).toEqual({ isSuccess: false, errors: null, itemId: "g2" });
  });
});
