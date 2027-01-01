import { describe, expect, it } from "vitest";
import type { ITenantLoginPolicy } from "@blocks-idp/authentication/models/login-policy.model";
import { locksEveryone, toSaveLoginPolicyRequest, withEmailOtpDefault } from "./login-policy.util";

const ALL_ON: ITenantLoginPolicy = {
  allowEmbedded: true,
  allowOidc: true,
  allowPassword: true,
  allowSocial: true,
  allowEmailOtp: false,
};

describe("login-policy.util", () => {
  describe("locksEveryone", () => {
    it("is false while a place and a method are on", () => {
      expect(locksEveryone(ALL_ON)).toBe(false);
    });

    it("is true with no place on", () => {
      expect(locksEveryone({ ...ALL_ON, allowEmbedded: false, allowOidc: false })).toBe(true);
    });

    // C3: email code never counts as the method that must stay on.
    it("is true with Password and Social off, even with Email code on", () => {
      expect(
        locksEveryone({ ...ALL_ON, allowPassword: false, allowSocial: false, allowEmailOtp: true }),
      ).toBe(true);
    });
  });

  describe("withEmailOtpDefault", () => {
    it("keeps a saved true", () => {
      expect(withEmailOtpDefault({ ...ALL_ON, allowEmailOtp: true }).allowEmailOtp).toBe(true);
    });

    it("reads a missing or non-boolean value as false and keeps the four switches", () => {
      const { allowEmbedded, allowOidc, allowPassword, allowSocial } = ALL_ON;
      const four = { allowEmbedded, allowOidc: !allowOidc, allowPassword, allowSocial };
      expect(withEmailOtpDefault(four)).toEqual({ ...four, allowEmailOtp: false });
      expect(withEmailOtpDefault({ ...four, allowEmailOtp: 1 }).allowEmailOtp).toBe(false);
    });
  });

  describe("toSaveLoginPolicyRequest", () => {
    it("always carries allowEmailOtp next to the four switches", () => {
      expect(toSaveLoginPolicyRequest(ALL_ON)).toEqual(ALL_ON);
      expect(Object.keys(toSaveLoginPolicyRequest(ALL_ON))).toHaveLength(5);
    });
  });
});
