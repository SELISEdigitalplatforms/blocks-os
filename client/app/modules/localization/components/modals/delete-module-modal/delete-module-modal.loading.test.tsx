// SPEC27: how the Delete module dialog behaves while the module's key count is being fetched.
import "@/modules/localization/i18n";
import { act, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { Dialog } from "@/components/ui-kits/dialog/dialog";
import DeleteModuleModal, { KEY_COUNT_SPINNER_DELAY_MS } from "./delete-module-modal";

const deleteModuleMock = vi.fn();
type KeyCountState = { data?: number; isLoading: boolean; isFetching: boolean; refetch: () => void };
let keyCountState: KeyCountState;

vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await import("@/modules/localization/test-utils/i18n-mock")).i18nMock,
  useScopedPath: () => (p: string) => `/scoped/${p}`,
}));
vi.mock("react-router", () => ({ useNavigate: () => vi.fn() }));
vi.mock("@/hooks/use-toast", () => ({ toast: vi.fn() }));
vi.mock("@/modules/localization/hooks/use-language-manager", () => ({
  useDeleteLanguageModule: () => ({ isPending: false, mutateAsync: deleteModuleMock }),
  useGetModuleKeyCount: () => keyCountState,
}));

const module = { itemId: "m1", moduleName: "Alpha" } as never;
const modules = [
  { itemId: "m1", moduleName: "Alpha" },
  { itemId: "m2", moduleName: "Beta" },
];

const setKeyCount = (data: number | undefined, opts: { loading?: boolean; fetching?: boolean } = {}) => {
  const isLoading = opts.loading ?? false;
  keyCountState = { data, isLoading, isFetching: opts.fetching ?? isLoading, refetch: vi.fn() };
};

const modal = () => (
  <Dialog open onOpenChange={() => {}}>
    <DeleteModuleModal module={module} modules={modules} onClose={vi.fn()} />
  </Dialog>
);

const button = (name: string) => screen.getByRole("button", { name }) as HTMLButtonElement;

describe("modals/delete-module-modal — key count loading (SPEC27)", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.useFakeTimers();
  });
  afterEach(() => {
    vi.useRealTimers();
  });

  describe("when the row menu already fetched the count", () => {
    it("opens with the key choices and no loading text or spinner", () => {
      setKeyCount(3);
      render(modal());
      expect(screen.queryByText(/Checking keys in/)).toBeNull();
      expect(screen.queryByTestId("module-key-count-loading")).toBeNull();
      expect(screen.getByTestId("module-key-actions")).toBeTruthy();
      expect(screen.getByText("What should happen to the keys?")).toBeTruthy();
    });

    it("opens with the plain confirmation for a module without keys", () => {
      setKeyCount(0);
      render(modal());
      expect(screen.getByText(/Are you sure you want to delete/)).toBeTruthy();
      expect(screen.queryByTestId("module-key-actions")).toBeNull();
      expect(button("Delete").disabled).toBe(false);
    });

    it("does not clip the key choices, so the target module list can open fully", () => {
      setKeyCount(3);
      render(modal());
      expect(screen.getByTestId("module-key-actions").className).not.toContain("overflow-hidden");
    });

    it("never shows the old skeleton placeholder", () => {
      setKeyCount(undefined, { loading: true });
      const { container } = render(modal());
      act(() => vi.advanceTimersByTime(KEY_COUNT_SPINNER_DELAY_MS * 3));
      expect(container.ownerDocument.querySelector(".animate-pulse")).toBeNull();
    });
  });

  describe("when the count is still on its way", () => {
    it("shows only the checking text, without a spinner, before the delay passes", () => {
      setKeyCount(undefined, { loading: true });
      render(modal());
      expect(screen.getByText(/Checking keys in/)).toBeTruthy();
      act(() => vi.advanceTimersByTime(KEY_COUNT_SPINNER_DELAY_MS - 1));
      expect(screen.queryByTestId("module-key-count-loading")).toBeNull();
    });

    it("adds a small spinner once the delay passes", () => {
      setKeyCount(undefined, { loading: true });
      render(modal());
      act(() => vi.advanceTimersByTime(KEY_COUNT_SPINNER_DELAY_MS));
      const spinner = screen.getByTestId("module-key-count-loading");
      expect(spinner.getAttribute("aria-hidden")).toBe("true");
      expect(spinner.getAttribute("class")).toContain("motion-reduce:animate-none");
    });

    it("marks the description busy while loading and not after", () => {
      setKeyCount(undefined, { loading: true });
      const { rerender } = render(modal());
      expect(screen.getByText(/Checking keys in/).closest("[aria-busy]")?.getAttribute("aria-busy")).toBe(
        "true",
      );
      setKeyCount(0);
      rerender(modal());
      expect(screen.getByText(/Are you sure you want to delete/).closest("[aria-busy]")).toBeNull();
    });

    it("keeps Delete disabled until the count arrives", () => {
      setKeyCount(undefined, { loading: true });
      const { rerender } = render(modal());
      expect(button("Delete").disabled).toBe(true);
      setKeyCount(0);
      rerender(modal());
      expect(button("Delete").disabled).toBe(false);
    });

    it("removes the spinner as soon as the count arrives", () => {
      setKeyCount(undefined, { loading: true });
      const { rerender } = render(modal());
      act(() => vi.advanceTimersByTime(KEY_COUNT_SPINNER_DELAY_MS));
      expect(screen.getByTestId("module-key-count-loading")).toBeTruthy();
      setKeyCount(2);
      rerender(modal());
      expect(screen.queryByTestId("module-key-count-loading")).toBeNull();
      expect(screen.queryByText(/Checking keys in/)).toBeNull();
    });

    it("shows no spinner when the count arrives before the delay", () => {
      setKeyCount(undefined, { loading: true });
      const { rerender } = render(modal());
      act(() => vi.advanceTimersByTime(KEY_COUNT_SPINNER_DELAY_MS / 2));
      setKeyCount(2);
      rerender(modal());
      act(() => vi.advanceTimersByTime(KEY_COUNT_SPINNER_DELAY_MS));
      expect(screen.queryByTestId("module-key-count-loading")).toBeNull();
    });

    it("grows the key choices into view, clipped while they grow", () => {
      setKeyCount(undefined, { loading: true });
      const { rerender } = render(modal());
      expect(screen.queryByTestId("module-key-actions")).toBeNull();
      setKeyCount(2);
      rerender(modal());
      const block = screen.getByTestId("module-key-actions");
      expect(block.className).toContain("overflow-hidden");
      expect(block.className).toContain("-mt-4");
      expect(screen.getByRole("radio", { name: "Move all keys to another module" })).toBeTruthy();
    });

    it("does not add the key choices when the module turns out to have no keys", () => {
      setKeyCount(undefined, { loading: true });
      const { rerender } = render(modal());
      setKeyCount(0);
      rerender(modal());
      expect(screen.queryByTestId("module-key-actions")).toBeNull();
      expect(screen.getByText(/Are you sure you want to delete/)).toBeTruthy();
    });
  });

  describe("when a cached count is being checked again", () => {
    it("shows the cached choices without loading text but disables Move keys & delete module", () => {
      setKeyCount(2, { fetching: true });
      render(modal());
      expect(screen.queryByText(/Checking keys in/)).toBeNull();
      expect(screen.queryByTestId("module-key-count-loading")).toBeNull();
      fireEvent.click(screen.getByRole("combobox", { name: "Target module" }));
      fireEvent.click(screen.getByRole("option", { name: "Beta" }));
      expect(button("Move keys & delete module").disabled).toBe(true);
    });

    it("disables Delete module & keys until the check finishes", () => {
      setKeyCount(2, { fetching: true });
      const { rerender } = render(modal());
      fireEvent.click(screen.getByRole("radio", { name: "Delete all keys with the module" }));
      expect(button("Delete module & keys").disabled).toBe(true);
      setKeyCount(2);
      rerender(modal());
      expect(button("Delete module & keys").disabled).toBe(false);
    });

    it("disables Delete for a module without keys until the check finishes", () => {
      setKeyCount(0, { fetching: true });
      const { rerender } = render(modal());
      expect(button("Delete").disabled).toBe(true);
      setKeyCount(0);
      rerender(modal());
      expect(button("Delete").disabled).toBe(false);
    });

    it("switches to the key choices when the fresh count finds keys the cache missed", () => {
      setKeyCount(0, { fetching: true });
      const { rerender } = render(modal());
      expect(screen.queryByTestId("module-key-actions")).toBeNull();
      setKeyCount(4);
      rerender(modal());
      expect(screen.getByTestId("module-key-actions")).toBeTruthy();
      expect(screen.getByText("4 keys")).toBeTruthy();
      fireEvent.click(button("Cancel"));
      expect(deleteModuleMock).not.toHaveBeenCalled();
    });
  });
});
