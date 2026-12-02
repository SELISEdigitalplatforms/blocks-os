import { renderHook, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { createElement, type ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({ setOrganizationDefaults: vi.fn() }));

vi.mock("@blocks-communication/mail/services/email.services", () => ({
  emailService: { setOrganizationDefaults: h.setOrganizationDefaults },
}));

import { useSetOrganizationDefaults } from "./use-email-config";

const setup = () => {
  const queryClient = new QueryClient({ defaultOptions: { mutations: { retry: false } } });
  const invalidate = vi.spyOn(queryClient, "invalidateQueries");
  const wrapper = ({ children }: { children: ReactNode }) =>
    createElement(QueryClientProvider, { client: queryClient }, children);
  const { result } = renderHook(() => useSetOrganizationDefaults(), { wrapper });
  return { result, invalidate };
};

describe("useSetOrganizationDefaults", () => {
  beforeEach(() => {
    vi.resetAllMocks();
  });

  it("sends the request and refetches the configuration lists (H2)", async () => {
    h.setOrganizationDefaults.mockResolvedValue({ isSuccess: true, errors: null, itemId: "g2" });
    const { result, invalidate } = setup();

    await result.current.mutateAsync({ configurationId: "g2", add: ["acme"], remove: [] });

    expect(h.setOrganizationDefaults.mock.calls[0][0]).toEqual({
      configurationId: "g2",
      add: ["acme"],
      remove: [],
    });
    await waitFor(() => expect(invalidate).toHaveBeenCalledWith({ queryKey: ["email-configs"] }));
  });

  it("refetches nothing when the request fails (C15)", async () => {
    h.setOrganizationDefaults.mockRejectedValue({
      errors: { ConfigurationId: "Configuration not found" },
    });
    const { result, invalidate } = setup();

    await expect(
      result.current.mutateAsync({ configurationId: "g2", add: ["acme"], remove: [] }),
    ).rejects.toMatchObject({ errors: { ConfigurationId: "Configuration not found" } });
    expect(invalidate).not.toHaveBeenCalled();
  });
});
