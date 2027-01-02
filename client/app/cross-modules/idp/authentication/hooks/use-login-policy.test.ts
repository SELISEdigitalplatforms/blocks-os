import { act, renderHook, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider, onlineManager } from "@tanstack/react-query";
import { createElement, type ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { createWrapper } from "@/test-utils/test-providers/query-client";
import { loginPolicyService } from "@blocks-idp/authentication/services/login-policy.service";
import { useGetTenantLoginPolicy, useSaveTenantLoginPolicy } from "./use-login-policy";

const h = vi.hoisted(() => ({ tenantId: "tenant-1" as string | undefined }));

vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  useProjectStore: () => ({ selectedProject: h.tenantId ? { tenantId: h.tenantId } : undefined }),
}));
vi.mock("@blocks-idp/authentication/services/login-policy.service", () => ({
  loginPolicyService: { getTenantPolicy: vi.fn(), saveTenantPolicy: vi.fn() },
}));

const POLICY = {
  allowEmbedded: true,
  allowOidc: true,
  allowPassword: false,
  allowSocial: true,
  allowEmailOtp: true,
};

describe("use-login-policy hooks", () => {
  beforeEach(() => {
    vi.resetAllMocks();
    h.tenantId = "tenant-1";
  });

  it("loads the tenant policy when a project is selected", async () => {
    vi.mocked(loginPolicyService.getTenantPolicy).mockResolvedValue({
      isSuccess: true,
      loginPolicy: POLICY,
    });

    const { result } = renderHook(() => useGetTenantLoginPolicy(), { wrapper: createWrapper() });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data?.loginPolicy).toEqual(POLICY);
  });

  it("does not load without a selected project", () => {
    h.tenantId = undefined;

    const { result } = renderHook(() => useGetTenantLoginPolicy(), { wrapper: createWrapper() });

    expect(result.current.fetchStatus).toBe("idle");
    expect(loginPolicyService.getTenantPolicy).not.toHaveBeenCalled();
  });

  it("does not load when disabled", () => {
    renderHook(() => useGetTenantLoginPolicy(false), { wrapper: createWrapper() });

    expect(loginPolicyService.getTenantPolicy).not.toHaveBeenCalled();
  });

  // os#660 §6.3.3: read the latest values once, put the changes on top, send the result.
  describe("useSaveTenantLoginPolicy", () => {
    const KEY = ["authentication", "login-policy", "tenant-1"];
    const SAVED = { ...POLICY, allowPassword: true, allowEmailOtp: false };

    const setup = (cached?: unknown) => {
      const client = new QueryClient({
        defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
      });
      if (cached) client.setQueryData(KEY, cached);
      const wrapper = ({ children }: { children: ReactNode }) =>
        createElement(QueryClientProvider, { client }, children);
      const { result } = renderHook(() => useSaveTenantLoginPolicy(), { wrapper });
      return { client, result };
    };

    it("saves the policy: one read, the changes on top, one save, and the cache holds what was sent", async () => {
      vi.mocked(loginPolicyService.getTenantPolicy).mockResolvedValue({
        isSuccess: true,
        loginPolicy: { ...SAVED, allowEmailOtp: true },
      });
      vi.mocked(loginPolicyService.saveTenantPolicy).mockResolvedValue({ isSuccess: true });
      const { client, result } = setup({ isSuccess: true, loginPolicy: SAVED });

      let outcome: unknown;
      await act(async () => {
        outcome = await result.current.mutateAsync({ allowSocial: false });
      });

      const sent = { ...SAVED, allowEmailOtp: true, allowSocial: false };
      expect(outcome).toEqual({ status: "saved", policy: sent });
      expect(loginPolicyService.getTenantPolicy).toHaveBeenCalledTimes(1);
      expect(loginPolicyService.saveTenantPolicy).toHaveBeenCalledExactlyOnceWith(sent);
      expect(
        vi.mocked(loginPolicyService.getTenantPolicy).mock.invocationCallOrder[0],
      ).toBeLessThan(vi.mocked(loginPolicyService.saveTenantPolicy).mock.invocationCallOrder[0]);
      expect(client.getQueryData(KEY)).toEqual({ isSuccess: true, loginPolicy: sent });
      // No read after the save.
      expect(loginPolicyService.getTenantPolicy).toHaveBeenCalledTimes(1);
    });

    it.each([
      ["the read fails", () => Promise.reject(new Error("Failed to fetch"))],
      ["the answer is refused", () => Promise.resolve({ isSuccess: false })],
      ["the answer has no values", () => Promise.resolve({ isSuccess: true, loginPolicy: null })],
    ])("not loaded when %s: nothing is sent and the cache stays", async (_label, read) => {
      vi.mocked(loginPolicyService.getTenantPolicy).mockImplementation(read as never);
      const cached = { isSuccess: true, loginPolicy: SAVED };
      const { client, result } = setup(cached);

      let outcome: unknown;
      await act(async () => {
        outcome = await result.current.mutateAsync({ allowSocial: false });
      });

      expect(outcome).toEqual({ status: "not-loaded" });
      expect(loginPolicyService.saveTenantPolicy).not.toHaveBeenCalled();
      expect(client.getQueryData(KEY)).toEqual(cached);
    });

    it("locked when the latest values and the changes lock everyone out: nothing is sent, the cache has the latest", async () => {
      const latest = { isSuccess: true, loginPolicy: { ...SAVED, allowPassword: false } };
      vi.mocked(loginPolicyService.getTenantPolicy).mockResolvedValue(latest);
      const { client, result } = setup({ isSuccess: true, loginPolicy: SAVED });

      let outcome: unknown;
      await act(async () => {
        outcome = await result.current.mutateAsync({ allowSocial: false });
      });

      expect(outcome).toEqual({ status: "locked" });
      expect(loginPolicyService.saveTenantPolicy).not.toHaveBeenCalled();
      expect(client.getQueryData(KEY)).toEqual(latest);
    });

    it("refused when IAM answers isSuccess false: its errors, and the cache has the latest read", async () => {
      const latest = { isSuccess: true, loginPolicy: SAVED };
      const errors = { login_policy: "Refused." };
      vi.mocked(loginPolicyService.getTenantPolicy).mockResolvedValue(latest);
      vi.mocked(loginPolicyService.saveTenantPolicy).mockResolvedValue({
        isSuccess: false,
        errors,
      });
      const { client, result } = setup();

      let outcome: unknown;
      await act(async () => {
        outcome = await result.current.mutateAsync({ allowSocial: false });
      });

      expect(outcome).toEqual({ status: "refused", errors });
      expect(client.getQueryData(KEY)).toEqual(latest);
    });

    it("throws when the save request fails, as before", async () => {
      vi.mocked(loginPolicyService.getTenantPolicy).mockResolvedValue({
        isSuccess: true,
        loginPolicy: SAVED,
      });
      const failure = { errors: { general: "Request failed" } };
      vi.mocked(loginPolicyService.saveTenantPolicy).mockRejectedValue(failure);
      const { result } = setup();

      await act(async () => {
        await expect(result.current.mutateAsync({})).rejects.toBe(failure);
      });
    });

    it("cancels an older read that is still running, so its late answer does not replace the values", async () => {
      let answerOlder: (value: unknown) => void = () => undefined;
      vi.mocked(loginPolicyService.getTenantPolicy)
        .mockImplementationOnce(() => new Promise((resolve) => (answerOlder = resolve)) as never)
        .mockResolvedValue({ isSuccess: true, loginPolicy: SAVED });
      vi.mocked(loginPolicyService.saveTenantPolicy).mockResolvedValue({ isSuccess: true });
      const { client, result } = setup();
      void client
        .fetchQuery({ queryKey: KEY, queryFn: () => loginPolicyService.getTenantPolicy() })
        .catch(() => undefined);

      await act(async () => {
        await result.current.mutateAsync({ allowSocial: false });
      });
      answerOlder({
        isSuccess: true,
        loginPolicy: { ...SAVED, allowSocial: true, allowOidc: false },
      });
      await new Promise((resolve) => setTimeout(resolve, 0));

      expect(client.getQueryData(KEY)).toEqual({
        isSuccess: true,
        loginPolicy: { ...SAVED, allowSocial: false },
      });
    });

    it("saves while the browser is offline instead of waiting", async () => {
      onlineManager.setOnline(false);
      try {
        vi.mocked(loginPolicyService.getTenantPolicy).mockRejectedValue(
          new TypeError("Failed to fetch"),
        );
        const { result } = setup();
        let outcome: unknown;
        await act(async () => {
          outcome = await result.current.mutateAsync({ allowSocial: false });
        });
        expect(outcome).toEqual({ status: "not-loaded" });
      } finally {
        onlineManager.setOnline(true);
      }
    });
  });
});
