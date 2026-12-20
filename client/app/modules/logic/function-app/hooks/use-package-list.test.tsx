import { beforeEach, describe, expect, it, vi } from "vitest";
import { act, renderHook, waitFor } from "@testing-library/react";
import { makeHookWrapper } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));
// The Function BE and gateway call services: the same mock answers them.
vi.mock("@/modules/logic/function-app/services/function-be.service", () => ({
  get functionBeService() {
    return service.current;
  },
}));
vi.mock("@/modules/logic/function-app/services/function-call.service", () => ({
  get functionCallService() {
    return service.current;
  },
}));
// Workspace diffs come from the source control service; the same mock answers them.
vi.mock("@/modules/logic/function-app/components/scm/scm.service", () => ({
  get scmService() {
    return service.current;
  },
}));
const toasts = vi.hoisted(() => ({ showErrorToast: vi.fn(), showInfoToast: vi.fn(), showSuccessToast: vi.fn() }));
vi.mock("@/hooks/use-toast", () => toasts);

import { usePackageList } from "@/modules/logic/function-app/hooks/use-package-list";

const PACKAGE_JSON = "package.json";

describe("usePackageList", () => {
  beforeEach(() => {
    Object.values(toasts).forEach((toast) => toast.mockReset());
    service.current = createServiceMock();
    service.current.getWorkspace.mockResolvedValue(
      workspaceFixture({ baseCommitId: null, headCommitId: null, version: 3, files: [{ path: PACKAGE_JSON, hash: "p", size: 1, status: "added" }] }),
    );
    service.current.getDiff.mockResolvedValue([
      { path: PACKAGE_JSON, status: "added", oldContent: null, newContent: JSON.stringify({ type: "module", dependencies: { zod: "3.23.8" } }) },
    ]);
  });

  it("adding writes package.json with the working copy version", async () => {
    service.current.saveFile.mockResolvedValue({ version: 4, hash: "q", findings: [] });
    const { result } = renderHook(() => usePackageList(), { wrapper: makeHookWrapper() });
    await waitFor(() => expect(result.current.packages).toEqual({ zod: "3.23.8" }));

    await act(() => result.current.add("dayjs", "1.11.13"));

    const [path, content, version] = service.current.saveFile.mock.calls[0];
    expect([path, version]).toEqual([PACKAGE_JSON, 3]);
    expect(JSON.parse(content).dependencies).toEqual({ zod: "3.23.8", dayjs: "1.11.13" });
  });

  it("a version conflict on save reloads the list and asks to try again, without overwriting", async () => {
    service.current.saveFile.mockRejectedValue({ status: 409, errors: { code: "FN_CONFLICT", message: "changed" } });
    const { result } = renderHook(() => usePackageList(), { wrapper: makeHookWrapper() });
    await waitFor(() => expect(result.current.packages).toEqual({ zod: "3.23.8" }));
    const reads = service.current.getWorkspace.mock.calls.length;

    let saved = true;
    await act(async () => {
      saved = await result.current.remove("zod");
    });

    expect(saved).toBe(false);
    expect(service.current.saveFile).toHaveBeenCalledTimes(1);
    expect(toasts.showInfoToast).toHaveBeenCalled();
    await waitFor(() => expect(service.current.getWorkspace.mock.calls.length).toBeGreaterThan(reads));
  });
});
