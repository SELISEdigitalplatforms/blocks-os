import { beforeEach, describe, expect, it, vi } from "vitest";
import { act, renderHook } from "@testing-library/react";

const mocks = vi.hoisted(() => ({
  versions: vi.fn(),
  list: { add: vi.fn(), replace: vi.fn(), packages: {} as Record<string, string> },
  check: vi.fn(),
  toast: vi.fn(),
}));
vi.mock("@seliseblocks/genesis-os", () => ({ useT: () => ({ t: (key: string) => key }) }));
vi.mock("@/hooks/use-toast", () => ({ showErrorToast: mocks.toast }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({ functionAppService: { getPackageVersions: mocks.versions } }));
vi.mock("@/modules/logic/function-app/hooks/use-package-list", () => ({ usePackageList: () => mocks.list }));
vi.mock("@/modules/logic/function-app/hooks/use-package-scan", () => ({ checkBeforeAdd: mocks.check }));

import { useAddLatestPackage } from "@/modules/logic/function-app/hooks/use-add-latest-package";
import { SDK_PACKAGE } from "@/modules/logic/function-app/constants/sdk-types";

describe("useAddLatestPackage", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    mocks.check.mockResolvedValue(true);
  });

  it("AddsThePackageAtItsLatestVersion", async () => {
    mocks.versions.mockResolvedValue({ name: "zod", latest: "3.2.0", versions: ["3.1.0", "3.2.0"] });
    const { result } = renderHook(() => useAddLatestPackage());
    await act(() => result.current.addLatest("zod"));
    expect(mocks.list.add).toHaveBeenCalledWith("zod", "3.2.0");
    expect(result.current.adding).toBeNull();
  });

  it("DoesNotAddWhenTheScanRefuses", async () => {
    mocks.check.mockResolvedValue(false);
    mocks.versions.mockResolvedValue({ name: "zod", latest: "3.2.0", versions: ["3.2.0"] });
    const { result } = renderHook(() => useAddLatestPackage());
    await act(() => result.current.addLatest("zod"));
    expect(mocks.list.add).not.toHaveBeenCalled();
  });

  it("ShowsAnErrorWhenThePackageHasNoVersion", async () => {
    mocks.versions.mockResolvedValue({ name: "zod", latest: null, versions: [] });
    const { result } = renderHook(() => useAddLatestPackage());
    await act(() => result.current.addLatest("zod"));
    expect(mocks.list.add).not.toHaveBeenCalled();
    expect(mocks.toast).toHaveBeenCalledWith({ errors: "PACKAGES.NO_VERSION" });
    expect(result.current.adding).toBeNull();
  });

  it("ReplacesTheOldSdkWithTheCurrentOneAtItsLatestVersion", async () => {
    mocks.versions.mockResolvedValue({ name: SDK_PACKAGE, latest: null, versions: ["1.0.0", "1.1.0"] });
    const { result } = renderHook(() => useAddLatestPackage());
    await act(() => result.current.replaceSdk("@blocks/functions"));
    expect(mocks.versions).toHaveBeenCalledWith(SDK_PACKAGE);
    expect(mocks.list.replace).toHaveBeenCalledWith("@blocks/functions", SDK_PACKAGE, "1.1.0");
  });
});
