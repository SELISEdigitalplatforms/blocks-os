import { renderHook, waitFor } from "@testing-library/react";
import { createElement, type ReactNode } from "react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { createWrapper } from "@/test-utils/test-providers/query-client";
import { identityProviderService } from "@blocks-idp/authentication/services/identity-provider.service";
import {
  useGetIdentityProviders,
  useGetIdentityProviderById,
  useCreateIdentityProvider,
  useUpdateIdentityProvider,
  useUpdateIdentityProviderStatus,
  useDeleteIdentityProvider,
} from "./use-identity-provider";

vi.mock("@blocks-idp/authentication/services/identity-provider.service", () => ({
  identityProviderService: {
    getAll: vi.fn(),
    getById: vi.fn(),
    create: vi.fn(),
    update: vi.fn(),
    updateStatus: vi.fn(),
    delete: vi.fn(),
  },
}));

describe("use-identity-provider hooks", () => {
  beforeEach(() => vi.clearAllMocks());

  it("useGetIdentityProviders fetches all providers", async () => {
    vi.mocked(identityProviderService.getAll).mockResolvedValue([] as never);
    const { result } = renderHook(() => useGetIdentityProviders({ projectId: "proj-1" }), {
      wrapper: createWrapper(),
    });
    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(identityProviderService.getAll).toHaveBeenCalled();
  });

  it("useGetIdentityProviders is disabled without a projectId", () => {
    const { result } = renderHook(() => useGetIdentityProviders({ projectId: "" }), {
      wrapper: createWrapper(),
    });
    expect(result.current.fetchStatus).toBe("idle");
    expect(identityProviderService.getAll).not.toHaveBeenCalled();
  });

  it("useGetIdentityProviderById is disabled without an id", () => {
    const { result } = renderHook(() => useGetIdentityProviderById(""), {
      wrapper: createWrapper(),
    });
    expect(result.current.fetchStatus).toBe("idle");
  });

  it("useGetIdentityProviderById fetches by id", async () => {
    vi.mocked(identityProviderService.getById).mockResolvedValue({} as never);
    const { result } = renderHook(() => useGetIdentityProviderById("p-1"), {
      wrapper: createWrapper(),
    });
    await waitFor(() => expect(result.current.isSuccess).toBe(true));
    expect(identityProviderService.getById).toHaveBeenCalledWith("p-1");
  });

  it("useCreateIdentityProvider creates a provider", async () => {
    vi.mocked(identityProviderService.create).mockResolvedValue({} as never);
    const { result } = renderHook(() => useCreateIdentityProvider(), {
      wrapper: createWrapper(),
    });
    await result.current.mutateAsync({ name: "p" } as never);
    expect(identityProviderService.create).toHaveBeenCalled();
  });

  it("useUpdateIdentityProvider updates by id", async () => {
    vi.mocked(identityProviderService.update).mockResolvedValue({} as never);
    const { result } = renderHook(() => useUpdateIdentityProvider(), {
      wrapper: createWrapper(),
    });
    await result.current.mutateAsync({ id: "p-1", provider: {} as never });
    expect(identityProviderService.update).toHaveBeenCalledWith("p-1", {});
  });

  it("useUpdateIdentityProviderStatus updates status", async () => {
    vi.mocked(identityProviderService.updateStatus).mockResolvedValue({} as never);
    const { result } = renderHook(() => useUpdateIdentityProviderStatus(), {
      wrapper: createWrapper(),
    });
    await result.current.mutateAsync({ id: "p-1", request: {} as never });
    expect(identityProviderService.updateStatus).toHaveBeenCalledWith("p-1", {});
  });

  it("useDeleteIdentityProvider deletes by id", async () => {
    vi.mocked(identityProviderService.delete).mockResolvedValue({} as never);
    const { result } = renderHook(() => useDeleteIdentityProvider(), {
      wrapper: createWrapper(),
    });
    await result.current.mutateAsync("p-1");
    expect(vi.mocked(identityProviderService.delete).mock.calls[0][0]).toBe("p-1");
  });

  // #414 C6 / T4: IAM can save the provider and then fail on its domains, so the list is
  // refreshed after a failed create or update as after a successful one.
  describe("C6: list invalidation on error", () => {
    const setup = () => {
      const client = new QueryClient({ defaultOptions: { mutations: { retry: false } } });
      const invalidate = vi.spyOn(client, "invalidateQueries");
      const wrapper = ({ children }: { children: ReactNode }) =>
        createElement(QueryClientProvider, { client }, children);
      return { invalidate, wrapper };
    };

    it("useCreateIdentityProvider invalidates identity-providers when create throws", async () => {
      vi.mocked(identityProviderService.create).mockRejectedValue(new Error("400"));
      const { invalidate, wrapper } = setup();
      const { result } = renderHook(() => useCreateIdentityProvider(), { wrapper });
      await expect(result.current.mutateAsync({} as never)).rejects.toThrow("400");
      await waitFor(() =>
        expect(invalidate).toHaveBeenCalledWith({ queryKey: ["identity-providers"] }),
      );
    });

    it("useUpdateIdentityProvider invalidates identity-providers when update throws", async () => {
      vi.mocked(identityProviderService.update).mockRejectedValue(new Error("400"));
      const { invalidate, wrapper } = setup();
      const { result } = renderHook(() => useUpdateIdentityProvider(), { wrapper });
      await expect(
        result.current.mutateAsync({ id: "p-1", provider: {} as never }),
      ).rejects.toThrow("400");
      await waitFor(() =>
        expect(invalidate).toHaveBeenCalledWith({ queryKey: ["identity-providers"] }),
      );
    });

    it("still invalidates after a successful update", async () => {
      vi.mocked(identityProviderService.update).mockResolvedValue({ isSuccess: true } as never);
      const { invalidate, wrapper } = setup();
      const { result } = renderHook(() => useUpdateIdentityProvider(), { wrapper });
      await result.current.mutateAsync({ id: "p-1", provider: {} as never });
      await waitFor(() =>
        expect(invalidate).toHaveBeenCalledWith({ queryKey: ["identity-providers"] }),
      );
    });
  });
});
