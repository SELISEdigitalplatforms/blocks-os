import { readFileSync } from "node:fs";
import path from "node:path";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { IPlatformBanner } from "@/components/platform-banner/platform-banner.types";

const store = vi.hoisted(() => ({ auth: { isAuthenticated: true } }));
vi.mock("@seliseblocks/genesis-os/store", () => ({
  useAuthStore: (selector: (state: { isAuthenticated: boolean }) => unknown) =>
    selector(store.auth),
  useImpersonateStore: Object.assign(() => ({}), { getState: () => ({}) }),
}));

const getActive = vi.hoisted(() => vi.fn());
vi.mock("@/components/platform-banner/platform-banner.service", () => ({
  getActivePlatformBanners: getActive,
}));

import {
  PlatformBannerStack,
  platformBannerDialogChunk,
} from "@/components/platform-banner/platform-banner-stack";
import { resetPlatformBannerPageView } from "@/components/platform-banner/platform-banner-storage";

const details = (overrides: Partial<NonNullable<IPlatformBanner["details"]>> = {}) => ({
  linkText: "",
  title: "We are updating roles and permissions",
  content: "Today, **10 December**, some roles change.",
  autoOpen: false,
  ...overrides,
});

/** The §6.1 answer. */
const a1: IPlatformBanner = {
  id: "a1",
  version: 3,
  type: "Warning",
  message: "We are updating roles and permissions today. You may need to update yours.",
  isClosable: true,
  details: details(),
};
const b2: IPlatformBanner = {
  id: "b2",
  version: 1,
  type: "Success",
  message: "Year-end release: see what is new in Blocks OS and Studio.",
  isClosable: false,
  details: null,
};

const banner = (id: string, overrides: Partial<IPlatformBanner> = {}): IPlatformBanner => ({
  id,
  version: 1,
  type: "Info",
  message: `Message ${id}`,
  isClosable: true,
  details: null,
  ...overrides,
});

const renderStack = () => {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = render(
    <QueryClientProvider client={queryClient}>
      <PlatformBannerStack />
    </QueryClientProvider>,
  );
  return { queryClient, ...view };
};

const notices = () => screen.findByRole("region", { name: "Notices" });
const strips = (region: HTMLElement) =>
  Array.from(region.querySelectorAll<HTMLElement>("[data-banner-type]"));

describe("PlatformBannerStack", () => {
  beforeEach(() => {
    store.auth.isAuthenticated = true;
    localStorage.clear();
    resetPlatformBannerPageView();
    getActive.mockReset();
    getActive.mockResolvedValue([a1, b2]);
  });

  afterEach(() => {
    cleanup();
    vi.restoreAllMocks();
  });

  it("asks nothing and shows nothing while signed out (C1, E8)", async () => {
    store.auth.isAuthenticated = false;
    renderStack();
    await act(async () => undefined);

    expect(getActive).not.toHaveBeenCalled();
    expect(screen.queryByRole("region", { name: "Notices" })).toBeNull();
    expect(document.documentElement).not.toHaveAttribute("data-platform-banners");
  });

  it("shows the banners in the returned order, named Notices, with their roles (H1, H2, C13, E1)", async () => {
    renderStack();
    const region = await notices();

    expect(getActive).toHaveBeenCalledTimes(1);
    expect(region.tagName).toBe("SECTION");
    expect(strips(region).map((s) => s.dataset.bannerType)).toEqual(["Warning", "Success"]);

    const [warning, success] = Array.from(region.querySelectorAll<HTMLElement>("[role]"));
    expect(warning).toHaveAttribute("role", "alert");
    expect(within(warning).getByText(a1.message)).toBeInTheDocument();
    expect(within(warning).getByRole("button", { name: "Learn more" })).toBeInTheDocument();
    expect(within(warning).getByRole("button", { name: "Close this notice" })).toBeInTheDocument();

    expect(success).toHaveAttribute("role", "status");
    expect(within(success).getByText(b2.message)).toBeInTheDocument();
    expect(within(success).queryAllByRole("button")).toHaveLength(0);
  });

  it.each([
    ["Info", "status"],
    ["Warning", "alert"],
    ["Critical", "alert"],
    ["Success", "status"],
  ] as const)("gives a %s strip role=%s", async (type, role) => {
    getActive.mockResolvedValue([banner("x", { type })]);
    renderStack();
    const region = await notices();

    expect(within(region).getByRole(role)).toContainElement(strips(region)[0]);
  });

  it("uses the banner's own link text when it has one, and shows text as text (H2, C10)", async () => {
    getActive.mockResolvedValue([
      banner("x", {
        message: "<b>Down</b> soon",
        details: details({ linkText: "Read <i>this</i>" }),
      }),
    ]);
    renderStack();
    const region = await notices();

    expect(within(region).getByText("<b>Down</b> soon")).toBeInTheDocument();
    expect(within(region).getByRole("button", { name: "Read <i>this</i>" })).toBeInTheDocument();
    expect(region.querySelector("b, i")).toBeNull();
  });

  it("shows at most the first 3 banners (E9)", async () => {
    getActive.mockResolvedValue(["d1", "d2", "d3", "d4"].map((id) => banner(id)));
    renderStack();
    const region = await notices();

    expect(within(region).getAllByRole("status")).toHaveLength(3);
    expect(within(region).queryByText("Message d4")).toBeNull();
  });

  it("opens the window from the link, closes it with Escape and returns focus to the link (H3, C13)", async () => {
    const user = userEvent.setup();
    renderStack();
    const region = await notices();
    const link = within(region).getByRole("button", { name: "Learn more" });

    await user.click(link);
    const dialog = await screen.findByRole("dialog", { name: a1.details!.title });
    expect(within(dialog).getByText("10 December").tagName).toBe("STRONG");
    expect(dialog).toContainElement(document.activeElement as HTMLElement);
    expect(within(dialog).getAllByRole("button", { name: "Close" }).length).toBeGreaterThan(0);

    await user.keyboard("{Escape}");
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    await waitFor(() => expect(link).toHaveFocus());
  });

  it("opens the link and closes the strip with the keyboard (C13)", async () => {
    const user = userEvent.setup();
    renderStack();
    await notices();

    await user.tab();
    expect(screen.getByRole("button", { name: "Learn more" })).toHaveFocus();
    await user.keyboard("{Enter}");
    await screen.findByRole("dialog");
    await user.keyboard("{Escape}");
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    await waitFor(() => expect(screen.getByRole("button", { name: "Learn more" })).toHaveFocus());

    await user.tab();
    expect(screen.getByRole("button", { name: "Close this notice" })).toHaveFocus();
    await user.keyboard(" ");
    expect(screen.queryByText(a1.message)).toBeNull();
  });

  it("hides a closed banner at once and keeps it closed until its version changes (H4, H5, E2, E3)", async () => {
    const user = userEvent.setup();
    const first = renderStack();
    await notices();

    await user.click(screen.getByRole("button", { name: "Close this notice" }));
    expect(screen.queryByText(a1.message)).toBeNull();
    expect(screen.getByText(b2.message)).toBeInTheDocument();
    expect(localStorage.getItem("platform-banner:closed:a1")).toBe("3");

    // A reload, and signing out and in again, keep it closed.
    first.unmount();
    resetPlatformBannerPageView();
    store.auth.isAuthenticated = false;
    const second = renderStack();
    second.unmount();
    store.auth.isAuthenticated = true;
    renderStack();
    await screen.findByText(b2.message);
    expect(screen.queryByText(a1.message)).toBeNull();
    cleanup();

    getActive.mockResolvedValue([{ ...a1, version: 4, message: "Edited." }, b2]);
    renderStack();
    expect(await screen.findByText("Edited.")).toBeInTheDocument();
  });

  it("brings a closed banner back after its hours, in a tab that stays open", async () => {
    getActive.mockResolvedValue([{ ...a1, reopenAfterHours: 720 }, b2]);
    renderStack();
    await notices();
    vi.useFakeTimers({ toFake: ["Date", "setTimeout", "clearTimeout"] });
    try {
      fireEvent.click(screen.getByRole("button", { name: "Close this notice" }));
      expect(screen.queryByText(a1.message)).toBeNull();

      // 30 days is past the longest browser timeout, so the wait takes two.
      act(() => vi.advanceTimersByTime(720 * 3_600_000 - 1));
      expect(screen.queryByText(a1.message)).toBeNull();
      act(() => vi.advanceTimersByTime(1));
      expect(screen.getByText(a1.message)).toBeInTheDocument();
    } finally {
      vi.useRealTimers();
    }
  });

  it("shows a banner that is not closable whatever storage holds, without a close button (C8)", async () => {
    localStorage.setItem("platform-banner:closed:b2", "1");
    renderStack();
    const region = await notices();

    expect(within(region).getByText(b2.message)).toBeInTheDocument();
    expect(within(region).getAllByRole("button", { name: "Close this notice" })).toHaveLength(1);
  });

  it("renders no stack and leaves html alone when every banner is closed or none is live (C5)", async () => {
    localStorage.setItem("platform-banner:closed:a1", "3");
    getActive.mockResolvedValue([a1]);
    renderStack();
    await waitFor(() => expect(getActive).toHaveBeenCalled());
    await act(async () => undefined);
    expect(screen.queryByRole("region", { name: "Notices" })).toBeNull();
    expect(document.documentElement).not.toHaveAttribute("data-platform-banners");
    cleanup();

    getActive.mockResolvedValue([]);
    renderStack();
    await waitFor(() => expect(getActive).toHaveBeenCalledTimes(2));
    await act(async () => undefined);
    expect(screen.queryByRole("region", { name: "Notices" })).toBeNull();
    expect(document.documentElement.style.getPropertyValue("--platform-banner-height")).toBe("");
  });

  it("shows nothing and raises nothing when GetActive fails (C2, E6)", async () => {
    getActive.mockRejectedValue(new Error("network"));
    renderStack();
    await waitFor(() => expect(getActive).toHaveBeenCalled());
    await act(async () => undefined);

    expect(screen.queryByRole("region", { name: "Notices" })).toBeNull();
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("sets and removes the layout attribute and height variable (H9, C5)", async () => {
    const { unmount } = renderStack();
    const region = await notices();
    const root = document.documentElement;

    expect(root).toHaveAttribute("data-platform-banners");
    expect(root.style.getPropertyValue("--platform-banner-height")).toMatch(/^\d+(\.\d+)?px$/);
    expect(region.className).toContain("sticky");
    expect(region.className).toContain("top-0");

    unmount();
    expect(root).not.toHaveAttribute("data-platform-banners");
    expect(root.style.getPropertyValue("--platform-banner-height")).toBe("");
  });

  it("opens a window by itself once per version (H6, E4)", async () => {
    const c3 = banner("c3", { version: 2, details: details({ title: "Auto c3", autoOpen: true }) });
    getActive.mockResolvedValue([c3]);
    const first = renderStack();

    expect(await screen.findByRole("dialog", { name: "Auto c3" })).toBeInTheDocument();
    expect(localStorage.getItem("platform-banner:opened:c3")).toBe("2");
    first.unmount();

    resetPlatformBannerPageView();
    const second = renderStack();
    await notices();
    await act(async () => undefined);
    expect(screen.queryByRole("dialog")).toBeNull();
    second.unmount();

    getActive.mockResolvedValue([{ ...c3, version: 3 }]);
    renderStack();
    expect(await screen.findByRole("dialog", { name: "Auto c3" })).toBeInTheDocument();
  });

  it("opens windows by themselves one at a time, in the stack's order (H6, E5)", async () => {
    const user = userEvent.setup();
    getActive.mockResolvedValue([
      banner("d4", { details: details({ title: "Window d4", autoOpen: true }) }),
      banner("e5", { details: details({ title: "Window e5", autoOpen: true }) }),
    ]);
    renderStack();

    expect(await screen.findByRole("dialog", { name: "Window d4" })).toBeInTheDocument();
    expect(screen.getAllByRole("dialog")).toHaveLength(1);

    await user.keyboard("{Escape}");
    expect(await screen.findByRole("dialog", { name: "Window e5" })).toBeInTheDocument();
    expect(screen.getAllByRole("dialog")).toHaveLength(1);
  });

  it("does not open a closed banner's window by itself (C9)", async () => {
    localStorage.setItem("platform-banner:closed:c3", "2");
    getActive.mockResolvedValue([
      banner("c3", { version: 2, details: details({ autoOpen: true }) }),
      b2,
    ]);
    renderStack();
    await screen.findByText(b2.message);
    await act(async () => undefined);

    expect(screen.queryByRole("dialog")).toBeNull();
    expect(localStorage.getItem("platform-banner:opened:c3")).toBeNull();
  });

  it("waits for a window the user opened before opening one by itself (C9)", async () => {
    const user = userEvent.setup();
    const { queryClient } = renderStack();
    await user.click(await screen.findByRole("button", { name: "Learn more" }));
    await screen.findByRole("dialog", { name: a1.details!.title });

    getActive.mockResolvedValue([
      a1,
      banner("f6", { details: details({ title: "Window f6", autoOpen: true }) }),
    ]);
    await act(() => queryClient.refetchQueries());
    expect(screen.getAllByRole("dialog")).toHaveLength(1);
    expect(screen.getByRole("dialog", { name: a1.details!.title })).toBeInTheDocument();

    await user.keyboard("{Escape}");
    expect(await screen.findByRole("dialog", { name: "Window f6" })).toBeInTheDocument();
  });

  it("opens a window by itself at most once per page view when storage is blocked (C6)", async () => {
    vi.spyOn(Storage.prototype, "getItem").mockImplementation(() => {
      throw new DOMException("blocked", "SecurityError");
    });
    vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => {
      throw new DOMException("blocked", "SecurityError");
    });
    const user = userEvent.setup();
    getActive.mockResolvedValue([
      banner("g7", { details: details({ title: "Window g7", autoOpen: true }) }),
    ]);
    const first = renderStack();
    await screen.findByRole("dialog", { name: "Window g7" });
    await user.keyboard("{Escape}");
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());

    await user.click(screen.getByRole("button", { name: "Close this notice" }));
    expect(screen.queryByText("Message g7")).toBeNull();

    // A remount in the same page view keeps both.
    first.unmount();
    renderStack();
    await waitFor(() => expect(getActive).toHaveBeenCalledTimes(2));
    await act(async () => undefined);
    expect(screen.queryByText("Message g7")).toBeNull();
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  it("removes the stack and the window when the user signs out (C1)", async () => {
    const user = userEvent.setup();
    const { rerender, queryClient } = renderStack();
    await user.click(await screen.findByRole("button", { name: "Learn more" }));
    await screen.findByRole("dialog", { name: a1.details!.title });

    store.auth.isAuthenticated = false;
    rerender(
      <QueryClientProvider client={queryClient}>
        <PlatformBannerStack />
      </QueryClientProvider>,
    );

    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
    expect(screen.queryByRole("region", { name: "Notices" })).toBeNull();
    expect(document.documentElement).not.toHaveAttribute("data-platform-banners");
  });

  it("keeps an open window when its banner disappears (C7, E10)", async () => {
    const user = userEvent.setup();
    const { queryClient } = renderStack();
    await user.click(await screen.findByRole("button", { name: "Learn more" }));
    await screen.findByRole("dialog", { name: a1.details!.title });

    getActive.mockResolvedValue([b2]);
    await act(() => queryClient.refetchQueries());

    await waitFor(() => expect(screen.queryByText(a1.message)).toBeNull());
    expect(screen.getByRole("dialog", { name: a1.details!.title })).toBeInTheDocument();
    await user.keyboard("{Escape}");
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
  });

  it("keeps the strip, shows nothing, and tries again on the next click when the window's chunk fails (C11)", async () => {
    const errors = vi.spyOn(console, "error").mockImplementation(() => undefined);
    const load = vi
      .spyOn(platformBannerDialogChunk, "load")
      .mockRejectedValueOnce(new Error("Failed to fetch dynamically imported module"));
    const user = userEvent.setup();
    renderStack();

    await user.click(await screen.findByRole("button", { name: "Learn more" }));
    await waitFor(() => expect(load).toHaveBeenCalledTimes(1));
    // React reports the failure it caught once its Suspense retry has run.
    await waitFor(() => expect(errors).toHaveBeenCalled(), { timeout: 3_000 });
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(screen.getByText(a1.message)).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "Learn more" }));
    await waitFor(() => expect(load).toHaveBeenCalledTimes(2));
    expect(await screen.findByRole("dialog", { name: a1.details!.title })).toBeInTheDocument();
  });
});

describe("platform-banner-stack.css", () => {
  const css = readFileSync(path.resolve(__dirname, "platform-banner-stack.css"), "utf8");

  it("moves the console header and the full-height layout below the stack (H9)", () => {
    expect(css).toMatch(
      /html\[data-platform-banners\] \.fixed\.left-0\.right-0\.top-0 \{\s*top: var\(--platform-banner-height, 0px\);/,
    );
    expect(css).toMatch(
      /html\[data-platform-banners\] \.h-screen \{\s*height: calc\(100vh - var\(--platform-banner-height, 0px\)\);/,
    );
    expect(css).not.toContain("merge");
  });
});
