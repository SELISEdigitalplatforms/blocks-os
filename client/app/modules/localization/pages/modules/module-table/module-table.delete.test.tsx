import { act, fireEvent, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { renderWithProviders } from "@/modules/localization/test-utils/render";
import { useGetLanguageModules } from "@/modules/localization/hooks/use-language-manager";
import { useCurrentUser } from "@/modules/localization/hooks/use-user-lookup";
import { ModuleTable } from "./module-table";

const deleteModalProps = vi.fn();
const prefetchKeyCountMock = vi.fn();

vi.mock("react-router", async (importOriginal) => ({
  ...(await importOriginal<typeof import("react-router")>()),
  useNavigate: () => vi.fn(),
}));
vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await import("@/modules/localization/test-utils/i18n-mock")).i18nMock,
  useScopedPath: () => (p: string) => `/scoped/${p}`,
}));
vi.mock("@/modules/localization/hooks/use-language-manager", () => ({
  useGetLanguageModules: vi.fn(),
  usePrefetchModuleKeyCount: () => prefetchKeyCountMock,
}));
vi.mock("@/modules/localization/hooks/use-user-lookup", () => ({
  useCurrentUser: vi.fn(),
}));
vi.mock("@/modules/localization/services/user-lookup.service", () => ({
  userLookupService: { getUsersByIds: vi.fn().mockResolvedValue({}) },
}));
vi.mock("@/modules/localization/components/modals/new-module/new-module", () => ({
  default: () => null,
}));
vi.mock("@/modules/localization/components/modals/edit-module/edit-module", () => ({
  default: () => null,
}));
vi.mock("@/modules/localization/components/modals/tag-glossary-modal/tag-glossary-modal", () => ({
  default: () => null,
}));
vi.mock("@/modules/localization/components/modals/delete-module-modal/delete-module-modal", () => ({
  default: (props: { module: { moduleName: string }; onClose: () => void }) => {
    deleteModalProps(props);
    return (
      <div>
        delete-dialog-{props.module.moduleName}
        <button onClick={props.onClose}>close-delete-dialog</button>
      </div>
    );
  },
}));

const mockModules = vi.mocked(useGetLanguageModules);
const mockCurrentUser = vi.mocked(useCurrentUser);

// More modules than one page (10) so pagination and search both narrow the visible rows.
const modulesData = Array.from({ length: 12 }, (_, i) => ({
  itemId: `m${i + 1}`,
  moduleName: `Module ${i + 1}`,
  createDate: "2026-01-01",
}));

const openRowMenu = async (user: ReturnType<typeof userEvent.setup>) => {
  const trigger = screen.getAllByRole("button").find((b) => b.className.includes("h-8 w-8 p-0"))!;
  await user.click(trigger);
};

describe("module-table (delete module)", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    mockCurrentUser.mockReturnValue({ data: undefined } as never);
    mockModules.mockReturnValue({
      isLoading: false,
      data: modulesData,
      refetch: vi.fn(),
    } as never);
  });

  it("opens the delete dialog with the full, unfiltered module list as move targets", async () => {
    vi.useFakeTimers();
    renderWithProviders(<ModuleTable />);

    // Narrow the table to a single row via search (the input debounces by 300ms).
    fireEvent.change(screen.getByPlaceholderText("Search modules..."), {
      target: { value: "Module 12" },
    });
    act(() => vi.advanceTimersByTime(300));
    expect(screen.queryByText("Module 1")).toBeNull();
    vi.useRealTimers();

    const user = userEvent.setup();
    await openRowMenu(user);
    await user.click(await screen.findByText("Delete"));

    expect(await screen.findByText("delete-dialog-Module 12")).toBeTruthy();
    const props = deleteModalProps.mock.lastCall![0];
    expect(props.module).toBe(modulesData[11]);
    expect(props.modules).toBe(modulesData);
  });

  it("closes the delete dialog when the modal calls onClose", async () => {
    const user = userEvent.setup();
    renderWithProviders(<ModuleTable />);

    await openRowMenu(user);
    await user.click(await screen.findByText("Delete"));
    expect(await screen.findByText("delete-dialog-Module 1")).toBeTruthy();

    await user.click(screen.getByText("close-delete-dialog"));
    expect(screen.queryByText("delete-dialog-Module 1")).toBeNull();
  });

  it("fetches the module's key count as soon as its row menu opens, before Delete is clicked", async () => {
    const user = userEvent.setup();
    renderWithProviders(<ModuleTable />);
    expect(prefetchKeyCountMock).not.toHaveBeenCalled();

    await openRowMenu(user);
    expect(await screen.findByText("Delete")).toBeTruthy();

    expect(prefetchKeyCountMock).toHaveBeenCalledTimes(1);
    expect(prefetchKeyCountMock).toHaveBeenCalledWith("m1");
    expect(deleteModalProps).not.toHaveBeenCalled();
  });

  it("fetches the key count of the row whose menu was opened", async () => {
    const user = userEvent.setup();
    renderWithProviders(<ModuleTable />);

    const triggers = screen.getAllByRole("button").filter((b) => b.className.includes("h-8 w-8 p-0"));
    await user.click(triggers[2]);
    await screen.findByText("Delete");

    expect(prefetchKeyCountMock).toHaveBeenCalledWith("m3");
    expect(prefetchKeyCountMock).not.toHaveBeenCalledWith("m1");
  });

  it("does not fetch any key count when rows are only clicked or hovered", async () => {
    const user = userEvent.setup();
    renderWithProviders(<ModuleTable />);

    await user.hover(screen.getByText("Module 2"));
    expect(prefetchKeyCountMock).not.toHaveBeenCalled();
  });
});
