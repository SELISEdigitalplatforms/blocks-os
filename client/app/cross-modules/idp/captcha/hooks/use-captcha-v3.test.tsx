import { renderHook, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({
  get: vi.fn(),
  save: vi.fn(),
  remove: vi.fn(),
}));

vi.mock("../services/captcha-v3.service", () => ({
  captchaV3Service: {
    getCaptchaV3Config: () => h.get(),
    saveCaptchaV3Config: (payload: unknown) => h.save(payload),
    deleteCaptchaV3Config: () => h.remove(),
  },
}));

import {
  captchaV3QueryKey,
  useDeleteCaptchaV3Config,
  useGetCaptchaV3Config,
  useSaveCaptchaV3Config,
} from "./use-captcha-v3";

const setup = () => {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
  const invalidate = vi.spyOn(client, "invalidateQueries");
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>{children}</QueryClientProvider>
  );
  return { wrapper, invalidate };
};

describe("use-captcha-v3 hooks", () => {
  beforeEach(() => vi.clearAllMocks());

  it("reads the settings once per project, under the captcha key", async () => {
    h.get.mockResolvedValue(null);
    const { wrapper } = setup();

    const { result } = renderHook(() => useGetCaptchaV3Config("tenant-1"), { wrapper });

    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(result.current.data).toBeNull();
    expect(h.get).toHaveBeenCalledTimes(1);
    expect(captchaV3QueryKey("tenant-1")).toEqual(["captcha-config", "v3", "tenant-1"]);
  });

  it("does not read without a project", () => {
    const { wrapper } = setup();

    renderHook(() => useGetCaptchaV3Config(""), { wrapper });

    expect(h.get).not.toHaveBeenCalled();
  });

  it("a save reads the v3 settings and the Secrets list again", async () => {
    h.save.mockResolvedValue({ isEnable: false });
    const { wrapper, invalidate } = setup();
    const { result } = renderHook(() => useSaveCaptchaV3Config(), { wrapper });

    await result.current.mutateAsync({ isEnable: false, captchaKey: "k", threshold: 0.5 });

    expect(h.save).toHaveBeenCalledWith({ isEnable: false, captchaKey: "k", threshold: 0.5 });
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ["captcha-config", "v3"] });
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ["secrets", "list"] });
  });

  it("a delete reads the v3 settings and the Secrets list again", async () => {
    h.remove.mockResolvedValue(undefined);
    const { wrapper, invalidate } = setup();
    const { result } = renderHook(() => useDeleteCaptchaV3Config(), { wrapper });

    await result.current.mutateAsync();

    expect(h.remove).toHaveBeenCalledTimes(1);
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ["captcha-config", "v3"] });
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ["secrets", "list"] });
  });
});
