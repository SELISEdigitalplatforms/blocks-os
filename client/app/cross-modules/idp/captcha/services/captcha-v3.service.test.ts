import { beforeEach, describe, expect, it, vi } from "vitest";
import { mockHttpClientFactory } from "@/test-utils/__mocks__";
import { http } from "@/lib/http/http-client";
import { CaptchaV3Service } from "./captcha-v3.service";
import { CAPTCHA_V3_ENDPOINTS } from "../constants/endpoint.constant";

vi.mock("@/lib/http/http-client", () => mockHttpClientFactory());

describe("CaptchaV3Service", () => {
  let service: CaptchaV3Service;

  beforeEach(() => {
    vi.clearAllMocks();
    service = new CaptchaV3Service();
  });

  it("uses the os addresses without an id", () => {
    expect(CAPTCHA_V3_ENDPOINTS).toEqual({
      GET: "/api/os/captcha-v3/get",
      SAVE: "/api/os/captcha-v3/save",
      DELETE: "/api/os/captcha-v3/delete",
    });
  });

  it("reads the settings", async () => {
    vi.mocked(http.get).mockResolvedValue({ isEnable: true });

    await expect(service.getCaptchaV3Config()).resolves.toEqual({ isEnable: true });
    expect(http.get).toHaveBeenCalledWith(CAPTCHA_V3_ENDPOINTS.GET);
  });

  it("answers null when nothing is saved (404)", async () => {
    vi.mocked(http.get).mockRejectedValue({ status: 404 });

    await expect(service.getCaptchaV3Config()).resolves.toBeNull();
  });

  it("passes on any other failure", async () => {
    vi.mocked(http.get).mockRejectedValue({ status: 500 });

    await expect(service.getCaptchaV3Config()).rejects.toEqual({ status: 500 });
  });

  it("saves and deletes", async () => {
    vi.mocked(http.post).mockResolvedValue({ isEnable: false });
    vi.mocked(http.delete).mockResolvedValue(undefined);
    const payload = { isEnable: false, captchaKey: "k", threshold: 0.5 };

    await service.saveCaptchaV3Config(payload);
    await service.deleteCaptchaV3Config();

    expect(http.post).toHaveBeenCalledWith(CAPTCHA_V3_ENDPOINTS.SAVE, payload);
    expect(http.delete).toHaveBeenCalledWith(CAPTCHA_V3_ENDPOINTS.DELETE);
  });
});
