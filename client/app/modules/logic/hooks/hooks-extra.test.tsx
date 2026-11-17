import React from "react";
import { act, renderHook, waitFor } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { afterEach, describe, expect, it, vi } from "vitest";
import { useCopyToClipboard } from "@/modules/logic/hooks/use-copy-to-clipboard";
import useRoutePathSegments from "@/modules/logic/hooks/use-path-segments";

describe("useRoutePathSegments", () => {
  it("builds breadcrumb segments with formatted labels", () => {
    const { result } = renderHook(() => useRoutePathSegments(), {
      wrapper: ({ children }) => (
        <MemoryRouter initialEntries={["/my-app/data-gateway"]}>
          {children}
        </MemoryRouter>
      ),
    });
    expect(result.current).toEqual([
      { href: "/my-app", label: "My App" },
      { href: "/my-app/data-gateway", label: "Data Gateway" },
    ]);
  });
});

describe("useCopyToClipboard", () => {
  afterEach(() => vi.restoreAllMocks());

  it("copies text and calls the success callback", async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.assign(navigator, { clipboard: { writeText } });
    const onSuccess = vi.fn();
    const { result } = renderHook(() => useCopyToClipboard());
    await act(async () => {
      await result.current.copy("hello", onSuccess);
    });
    expect(writeText).toHaveBeenCalledWith("hello");
    expect(onSuccess).toHaveBeenCalled();
  });

  it("reports an error when the clipboard API is missing", async () => {
    Object.assign(navigator, { clipboard: undefined });
    const onError = vi.fn();
    const { result } = renderHook(() => useCopyToClipboard());
    await act(async () => {
      await result.current.copy("x", undefined, onError);
    });
    expect(onError).toHaveBeenCalledWith(expect.any(Error));
  });

  it("reports an error when writeText rejects", async () => {
    const writeText = vi.fn().mockRejectedValue(new Error("denied"));
    Object.assign(navigator, { clipboard: { writeText } });
    const onError = vi.fn();
    const { result } = renderHook(() => useCopyToClipboard());
    await act(async () => {
      await result.current.copy("x", undefined, onError);
    });
    await waitFor(() => expect(onError).toHaveBeenCalledWith(expect.any(Error)));
  });
});
