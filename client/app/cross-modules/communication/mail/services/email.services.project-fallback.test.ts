import { beforeEach, describe, expect, it, vi } from "vitest";
import { mockHttpClientFactory } from "@/test-utils/__mocks__";
import { http } from "@/lib/http/http-client";
import EmailService from "./email.services";
import { MAIL_CONFIG_ENDPOINTS } from "../constants/endpoint.constant";

vi.mock("@/lib/http/http-client", () => mockHttpClientFactory());

describe("EmailService.setProjectFallback", () => {
  const service = new EmailService();

  beforeEach(() => {
    vi.clearAllMocks();
  });

  it("posts the configuration and the mark to Mail/SetProjectFallback", async () => {
    vi.mocked(http.post).mockResolvedValue({ isSuccess: true, errors: null, itemId: "g1" });

    const result = await service.setProjectFallback({
      configurationId: "g1",
      isProjectFallback: true,
    });

    expect(MAIL_CONFIG_ENDPOINTS.SET_PROJECT_FALLBACK).toMatch(/\/api\/os\/Mail\/SetProjectFallback$/);
    expect(http.post).toHaveBeenCalledWith(
      MAIL_CONFIG_ENDPOINTS.SET_PROJECT_FALLBACK,
      { configurationId: "g1", isProjectFallback: true },
      undefined,
      { absoluteUrl: true },
    );
    expect(result).toEqual({ isSuccess: true, errors: null, itemId: "g1" });
  });

  it("reports a refusal with its errors and the requested id", async () => {
    const errors = { ConfigurationId: "The platform default can't be the project default" };
    vi.mocked(http.post).mockResolvedValue({ isSuccess: false, errors });

    const result = await service.setProjectFallback({
      configurationId: "p1",
      isProjectFallback: true,
    });

    expect(result).toEqual({ isSuccess: false, errors, itemId: "p1" });
  });

  it("treats an empty answer as a failure", async () => {
    vi.mocked(http.post).mockResolvedValue(undefined);

    const result = await service.setProjectFallback({
      configurationId: "g1",
      isProjectFallback: false,
    });

    expect(result).toEqual({ isSuccess: false, errors: null, itemId: "g1" });
  });
});
