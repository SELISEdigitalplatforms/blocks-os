import { QueryClient } from "@tanstack/react-query";
import { afterEach, describe, expect, it, vi } from "vitest";
import {
  isFeatureAccessDenied,
  MY_ACCESS_KEY,
  refreshAccessOnce,
  resetAccessRefresh,
  SILENT_ACCESS_DENIED,
  watchAccessDenied,
} from "./access-denied";

const refusal = {
  status: 403,
  errors: { IsSuccess: false, Errors: { Message: "Forbidden: Feature_Access_Denied" } },
};

describe("isFeatureAccessDenied (SPEC37 §6.3)", () => {
  it("finds the refusal in a REST error, a GraphQL error and a string", () => {
    expect(isFeatureAccessDenied(refusal)).toBe(true);
    expect(
      isFeatureAccessDenied({
        errors: [{ extensions: { code: "FORBIDDEN" }, message: "Feature_Access_Denied" }],
      }),
    ).toBe(true);
    expect(isFeatureAccessDenied("Forbidden: Feature_Access_Denied")).toBe(true);
  });

  it("ignores other errors", () => {
    expect(isFeatureAccessDenied(null)).toBe(false);
    expect(isFeatureAccessDenied(undefined)).toBe(false);
    expect(
      isFeatureAccessDenied({ status: 503, errors: { Message: "Member_Access_Unavailable" } }),
    ).toBe(false);
    expect(isFeatureAccessDenied("nope")).toBe(false);
    const cyclic: Record<string, unknown> = {};
    cyclic.self = cyclic;
    expect(isFeatureAccessDenied(cyclic)).toBe(false);
  });
});

describe("refreshAccessOnce (C11)", () => {
  afterEach(() => resetAccessRefresh());

  it("refreshes the caller's access, at most once in a short while", () => {
    const client = new QueryClient();
    const invalidate = vi.spyOn(client, "invalidateQueries").mockResolvedValue();
    expect(refreshAccessOnce(client, 100_000)).toBe(true);
    expect(refreshAccessOnce(client, 101_000)).toBe(false);
    expect(refreshAccessOnce(client, 120_000)).toBe(true);
    expect(invalidate).toHaveBeenCalledTimes(2);
    expect(invalidate).toHaveBeenCalledWith({ queryKey: [...MY_ACCESS_KEY] });
  });
});

describe("watchAccessDenied", () => {
  afterEach(() => resetAccessRefresh());

  const setup = () => {
    const client = new QueryClient({
      defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
    });
    const invalidate = vi.spyOn(client, "invalidateQueries").mockResolvedValue();
    const toast = vi.fn();
    const stop = watchAccessDenied(client, toast);
    return { client, invalidate, toast, stop };
  };

  it("a refused query shows the toast and refreshes the access once", async () => {
    const { client, invalidate, toast, stop } = setup();
    await client
      .fetchQuery({ queryKey: ["roles"], queryFn: () => Promise.reject(refusal) })
      .catch(() => undefined);
    expect(toast).toHaveBeenCalledTimes(1);
    expect(invalidate).toHaveBeenCalledTimes(1);
    stop();
  });

  it("a refused mutation does the same", async () => {
    const { client, toast, stop } = setup();
    await client
      .getMutationCache()
      .build(client, { mutationFn: () => Promise.reject(refusal) })
      .execute(undefined)
      .catch(() => undefined);
    expect(toast).toHaveBeenCalledTimes(1);
    stop();
  });

  it("a refused name look-up stays silent (C12)", async () => {
    const { client, invalidate, toast, stop } = setup();
    await client
      .fetchQuery({
        queryKey: ["user"],
        queryFn: () => Promise.reject(refusal),
        meta: SILENT_ACCESS_DENIED,
      })
      .catch(() => undefined);
    expect(toast).not.toHaveBeenCalled();
    expect(invalidate).not.toHaveBeenCalled();
    stop();
  });

  it("other failures are left to the screen", async () => {
    const { client, toast, stop } = setup();
    await client
      .fetchQuery({ queryKey: ["x"], queryFn: () => Promise.reject(new Error("boom")) })
      .catch(() => undefined);
    expect(toast).not.toHaveBeenCalled();
    stop();
  });
});
