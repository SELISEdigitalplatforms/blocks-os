import { renderHook, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { createElement, type ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({ setProjectFallback: vi.fn() }));

vi.mock("@blocks-communication/mail/services/email.services", () => ({
  emailService: { setProjectFallback: h.setProjectFallback },
}));

import { useSetProjectFallback } from "./use-email-config";

describe("useSetProjectFallback", () => {
  beforeEach(() => {
    vi.resetAllMocks();
  });

  it("sends the request and refetches the configuration lists (H1, H3)", async () => {
    h.setProjectFallback.mockResolvedValue({ isSuccess: true, errors: null, itemId: "g1" });
    const queryClient = new QueryClient({ defaultOptions: { mutations: { retry: false } } });
    const invalidate = vi.spyOn(queryClient, "invalidateQueries");
    const wrapper = ({ children }: { children: ReactNode }) =>
      createElement(QueryClientProvider, { client: queryClient }, children);

    const { result } = renderHook(() => useSetProjectFallback(), { wrapper });
    await result.current.mutateAsync({ configurationId: "g1", isProjectFallback: true });

    expect(h.setProjectFallback.mock.calls[0][0]).toEqual({
      configurationId: "g1",
      isProjectFallback: true,
    });
    await waitFor(() => expect(invalidate).toHaveBeenCalledWith({ queryKey: ["email-configs"] }));
  });

  it("refetches nothing when the request fails (C14)", async () => {
    h.setProjectFallback.mockRejectedValue({
      errors: { ConfigurationId: "Configuration not found" },
    });
    const queryClient = new QueryClient({ defaultOptions: { mutations: { retry: false } } });
    const invalidate = vi.spyOn(queryClient, "invalidateQueries");
    const wrapper = ({ children }: { children: ReactNode }) =>
      createElement(QueryClientProvider, { client: queryClient }, children);

    const { result } = renderHook(() => useSetProjectFallback(), { wrapper });
    await expect(
      result.current.mutateAsync({ configurationId: "g1", isProjectFallback: true }),
    ).rejects.toMatchObject({ errors: { ConfigurationId: "Configuration not found" } });
    expect(invalidate).not.toHaveBeenCalled();
  });
});
