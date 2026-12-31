import { beforeEach, describe, expect, it, vi } from "vitest";
import { mockHttpClientFactory } from "@/test-utils/__mocks__";
import { http } from "@/lib/http/http-client";
import { API_BASES } from "@/constants/endpoint.constant";
import { LoginPolicyService } from "./login-policy.service";

vi.mock("@/lib/http/http-client", () => mockHttpClientFactory());

const ENDPOINT = `${API_BASES.IAM}/iam/login-policy`;
const POLICY = {
  allowEmbedded: true,
  allowOidc: false,
  allowPassword: true,
  allowSocial: true,
  allowEmailOtp: true,
};
const FOUR = { allowEmbedded: true, allowOidc: false, allowPassword: true, allowSocial: true };

describe("LoginPolicyService", () => {
  let service: LoginPolicyService;

  beforeEach(() => {
    service = new LoginPolicyService();
    vi.clearAllMocks();
  });

  it("GETs the tenant policy from the IAM endpoint", async () => {
    vi.mocked(http.get).mockResolvedValue({ isSuccess: true, loginPolicy: POLICY });

    const result = await service.getTenantPolicy();

    expect(http.get).toHaveBeenCalledWith(ENDPOINT, undefined, { absoluteUrl: true });
    expect(result.loginPolicy).toEqual(POLICY);
  });

  // C1: IAM before the email code API answers without the field; anything but a boolean is off.
  it.each([
    ["missing", FOUR],
    ["null", { ...FOUR, allowEmailOtp: null }],
    ["a string", { ...FOUR, allowEmailOtp: "true" }],
  ])("reads email code sign-in as off when the field is %s", async (_case, loginPolicy) => {
    vi.mocked(http.get).mockResolvedValue({ isSuccess: true, loginPolicy });

    const result = await service.getTenantPolicy();

    expect(result.loginPolicy).toEqual({ ...FOUR, allowEmailOtp: false });
  });

  it("passes an answer without a policy through unchanged", async () => {
    const answer = { isSuccess: false, errors: { load: "failed" } };
    vi.mocked(http.get).mockResolvedValue(answer);

    await expect(service.getTenantPolicy()).resolves.toBe(answer);
  });

  it("POSTs only the five switches, whatever else the policy object holds", async () => {
    vi.mocked(http.post).mockResolvedValue({ isSuccess: true });

    await service.saveTenantPolicy({ ...POLICY, extra: "dropped" } as typeof POLICY);

    expect(http.post).toHaveBeenCalledWith(ENDPOINT, POLICY, undefined, { absoluteUrl: true });
  });

  it("POSTs the policy to the IAM endpoint", async () => {
    vi.mocked(http.post).mockResolvedValue({ isSuccess: true });

    const result = await service.saveTenantPolicy(POLICY);

    expect(http.post).toHaveBeenCalledWith(ENDPOINT, POLICY, undefined, { absoluteUrl: true });
    expect(result.isSuccess).toBe(true);
  });
});
