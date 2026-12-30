import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

import { renderWithProviders } from "@/modules/localization/test-utils/render";
import { useGetLanguageModules } from "@/modules/localization/hooks/use-language-manager";
import { useCurrentUser } from "@/modules/localization/hooks/use-user-lookup";
import { localizationTransferApi } from "@/modules/localization/components/localization-transfer/localization-transfer-actions";
import { ModuleTable } from "./module-table";

const navigate = vi.fn();

vi.mock("react-router", async (importOriginal) => ({
  ...(await importOriginal<typeof import("react-router")>()),
  useNavigate: () => navigate,
}));
vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await import("@/modules/localization/test-utils/i18n-mock")).i18nMock,
  useScopedPath: () => (p: string) => `/scoped/${p}`,
}));
vi.mock("@/hooks/use-toast", () => ({ toast: vi.fn() }));
vi.mock("@/modules/localization/hooks/use-language-manager", () => ({
  useGetLanguageModules: vi.fn(),
  usePrefetchModuleKeyCount: () => () => {},
}));
vi.mock("@/modules/localization/hooks/use-user-lookup", () => ({
  useCurrentUser: vi.fn(),
}));
vi.mock("@/modules/localization/components/modals/new-module/new-module", () => ({
  default: () => null,
}));
vi.mock("@/modules/localization/services/user-lookup.service", () => ({
  userLookupService: { getUsersByIds: vi.fn().mockResolvedValue({}) },
}));

const mockModules = vi.mocked(useGetLanguageModules);

const exportButton = () => screen.getByRole("button", { name: /^Export (all|selected)/ });

const setModules = (data: { itemId: string; moduleName: string }[]) =>
  mockModules.mockReturnValue({ isLoading: false, data, refetch: vi.fn() } as never);

describe("language-module/module-table export selection", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(useCurrentUser).mockReturnValue({ data: undefined } as never);
    setModules([
      { itemId: "m1", moduleName: "Alpha" },
      { itemId: "m2", moduleName: "Beta" },
    ]);
  });

  it("exports the ticked modules and clears the selection", async () => {
    const start = vi
      .spyOn(localizationTransferApi, "startExport")
      .mockResolvedValue({ jobId: "e1" } as never);
    const user = userEvent.setup();
    renderWithProviders(<ModuleTable />);

    expect(exportButton().getAttribute("aria-label")).toBe("Export all");
    await user.click(screen.getByRole("checkbox", { name: "Select Beta" }));
    expect(exportButton().getAttribute("aria-label")).toBe("Export selected (1)");
    expect(navigate).not.toHaveBeenCalled();

    await user.click(screen.getByRole("checkbox", { name: "Select all modules on this page" }));
    expect(exportButton().getAttribute("aria-label")).toBe("Export selected (2)");

    await user.click(exportButton());
    await waitFor(() => expect(start.mock.calls[0]?.[0]).toEqual({ itemIds: ["m2", "m1"] }));
    await waitFor(() => expect(exportButton().getAttribute("aria-label")).toBe("Export all"));
  });

  it("keeps the selection across search and drops a module that is gone", async () => {
    const user = userEvent.setup();
    const { rerender } = renderWithProviders(<ModuleTable />);

    await user.click(screen.getByRole("checkbox", { name: "Select Alpha" }));
    await user.click(screen.getByRole("checkbox", { name: "Select Beta" }));
    await user.type(screen.getByPlaceholderText("Search modules..."), "Beta");
    // The search input debounces its change by 300ms.
    await waitFor(() => expect(screen.queryByText("Alpha")).toBeNull());
    expect(exportButton().getAttribute("aria-label")).toBe("Export selected (2)");

    setModules([{ itemId: "m2", moduleName: "Beta" }]);
    rerender(<ModuleTable />);
    expect(exportButton().getAttribute("aria-label")).toBe("Export selected (1)");
  });
});
