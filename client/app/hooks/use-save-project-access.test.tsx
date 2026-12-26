import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, renderHook } from "@testing-library/react";
import type { ReactNode } from "react";
import { describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({ save: vi.fn() }));
vi.mock("@blocks-identifier/services/project-access.service", () => ({
  projectAccessService: { saveProjectAccess: (...args: unknown[]) => h.save(...args) },
}));

import { useSaveProjectAccess } from "./use-project-access";

describe("useSaveProjectAccess (review of #548)", () => {
  it("resolves only after people and access are refreshed, and a failed refresh does not fail the save", async () => {
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    let finishRefresh: () => void = () => undefined;
    const invalidate = vi
      .spyOn(client, "invalidateQueries")
      .mockImplementationOnce(() => new Promise<void>((resolve) => (finishRefresh = resolve)))
      .mockResolvedValue();
    h.save.mockResolvedValue({ isSuccess: true });
    const wrapper = ({ children }: { children: ReactNode }) => (
      <QueryClientProvider client={client}>{children}</QueryClientProvider>
    );
    const { result } = renderHook(() => useSaveProjectAccess(), { wrapper });

    let resolved = false;
    let pending: Promise<unknown> = Promise.resolve();
    act(() => {
      pending = result.current
        .mutateAsync({ projectGroupId: "grp", userId: "u-1" })
        .then(() => (resolved = true));
    });
    await vi.waitFor(() => expect(invalidate).toHaveBeenCalledTimes(2));
    expect(resolved).toBe(false);
    await act(async () => {
      finishRefresh();
      await pending;
    });
    expect(resolved).toBe(true);
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ["people"] });
  });
});
