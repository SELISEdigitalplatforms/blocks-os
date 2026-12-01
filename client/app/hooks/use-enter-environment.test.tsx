import { act, renderHook } from "@testing-library/react";
import { describe, beforeEach, it, expect, vi } from "vitest";
import { useEnterEnvironment } from "./use-enter-environment";
import type { IProject } from "@/models/project.model";

const h = vi.hoisted(() => ({
  start: vi.fn(),
  navigate: vi.fn(),
  select: vi.fn(),
  group: vi.fn(),
}));
vi.mock("react-router", () => ({ useNavigate: () => h.navigate }));
vi.mock("@seliseblocks/genesis-os/hooks", () => ({
  useStartImpersonation: () => ({ mutateAsync: h.start }),
}));
vi.mock("@seliseblocks/genesis-os/store", () => ({
  useProjectStore: () => ({ setSelectedProject: h.select, setTenantGroup: h.group }),
}));
const project = {
  itemId: "dev",
  tenantId: "tenant-dev",
  tenantGroupId: "group",
  isDisabled: false,
} as IProject;

describe("useEnterEnvironment", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.start.mockResolvedValue({});
  });
  it("establishes the tenant session before selecting the environment and navigating", async () => {
    const { result } = renderHook(useEnterEnvironment);
    await act(() => result.current(project));
    expect(h.start).toHaveBeenCalledWith({ targeted_tenant_id: "tenant-dev" });
    expect(h.group).toHaveBeenCalledWith("group");
    expect(h.select).toHaveBeenCalledWith(project);
    expect(h.navigate).toHaveBeenCalledWith("/app/dev/dashboard");
    expect(h.start.mock.invocationCallOrder[0]).toBeLessThan(h.select.mock.invocationCallOrder[0]);
    expect(h.select.mock.invocationCallOrder[0]).toBeLessThan(
      h.navigate.mock.invocationCallOrder[0],
    );
  });
  it("leaves disabled environments unavailable", async () => {
    const { result } = renderHook(useEnterEnvironment);
    await act(() => result.current({ ...project, isDisabled: true }));
    expect(h.start).not.toHaveBeenCalled();
    expect(h.navigate).not.toHaveBeenCalled();
  });
  it("keeps the selection and route when the tenant session cannot start", async () => {
    h.start.mockRejectedValue(new Error("Access denied"));
    const { result } = renderHook(useEnterEnvironment);
    await expect(result.current(project)).rejects.toThrow("Access denied");
    expect(h.select).not.toHaveBeenCalled();
    expect(h.navigate).not.toHaveBeenCalled();
  });
});
