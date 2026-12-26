import { renderHook } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({
  impersonate: {
    isInitialized: true,
    isImpersonated: true,
    impersonatedTenantId: "t-prod" as string | null,
  },
  project: {
    data: { data: { tenantGroupId: "grp", environment: "prod" } },
    isError: false,
    refetch: vi.fn(),
  } as Record<string, unknown>,
  access: { data: undefined as unknown, isError: false, refetch: vi.fn() } as Record<
    string,
    unknown
  >,
  groupIds: [] as Array<string | undefined>,
}));

vi.mock("@seliseblocks/genesis-os/store", () => ({ useImpersonateStore: () => h.impersonate }));
vi.mock("@/hooks/use-project", () => ({ useGetProject: () => h.project }));
vi.mock("@/hooks/use-project-access", () => ({
  useGetMyAccess: (groupId?: string) => {
    h.groupIds.push(groupId);
    return h.access;
  },
}));

import { useEnvironmentAccess } from "./use-environment-access";

describe("useEnvironmentAccess (SPEC37 §6.2)", () => {
  beforeEach(() => {
    h.impersonate = { isInitialized: true, isImpersonated: true, impersonatedTenantId: "t-prod" };
    h.project = {
      data: { data: { tenantGroupId: "grp", environment: "prod" } },
      isError: false,
      refetch: vi.fn(),
    };
    h.access = { data: undefined, isError: false, refetch: vi.fn() };
    h.groupIds = [];
  });

  it("waits until the console has entered the environment", () => {
    h.impersonate = { isInitialized: true, isImpersonated: false, impersonatedTenantId: null };
    const { result } = renderHook(() => useEnvironmentAccess());
    expect(result.current.status).toBe("loading");
    expect(h.groupIds.every((id) => id === undefined)).toBe(true);
  });

  it("reads the grants of the open environment, not another one (C13)", () => {
    h.access = {
      data: {
        isOwner: false,
        ownerName: "Mira",
        environmentAccess: { "t-prod": ["secrets::view"], "t-dev": ["*"] },
      },
      isError: false,
      refetch: vi.fn(),
    };
    const { result } = renderHook(() => useEnvironmentAccess());
    expect(h.groupIds).toContain("grp");
    expect(result.current.status).toBe("ready");
    expect(result.current.can("secrets")).toBe(true);
    expect(result.current.can("roles")).toBe(false);
    expect(result.current.ownerName).toBe("Mira");
    expect(result.current.environment).toBe("prod");
  });

  it("an owner holds everything", () => {
    h.access = { data: { isOwner: true, environmentAccess: {} }, isError: false, refetch: vi.fn() };
    const { result } = renderHook(() => useEnvironmentAccess());
    expect(result.current.isOwner).toBe(true);
    expect(result.current.can("roles", "manage")).toBe(true);
  });

  it("a failed request is an error, and Try again asks again", () => {
    const refetch = vi.fn();
    const projectRefetch = vi.fn();
    h.access = { data: undefined, isError: true, refetch };
    h.project = { data: undefined, isError: true, refetch: projectRefetch };
    const { result } = renderHook(() => useEnvironmentAccess());
    expect(result.current.status).toBe("error");
    expect(result.current.can("secrets")).toBe(false);
    result.current.retry();
    expect(refetch).toHaveBeenCalled();
    expect(projectRefetch).toHaveBeenCalled();
  });

  it("an unsuccessful answer is an error too", () => {
    h.access = { data: { isSuccess: false }, isError: false, refetch: vi.fn() };
    const { result } = renderHook(() => useEnvironmentAccess());
    expect(result.current.status).toBe("error");
    expect(result.current.ownerName).toBeNull();
  });

  it("a failed background refresh keeps the earlier answer: status stays ready (review of #548)", () => {
    h.access = {
      data: { isOwner: false, environmentAccess: { "t-prod": ["secrets::view"] } },
      isError: true,
      refetch: vi.fn(),
    };
    h.project = {
      data: { data: { tenantGroupId: "grp", environment: "prod" } },
      isError: true,
      refetch: vi.fn(),
    };
    const { result } = renderHook(() => useEnvironmentAccess());
    expect(result.current.status).toBe("ready");
    expect(result.current.can("secrets")).toBe(true);
  });
});
