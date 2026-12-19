import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes } from "react-router";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { createWrapper } from "@/test-utils/test-providers/query-client";

const h = vi.hoisted(() => ({
  getBanners: vi.fn(),
  getBanner: vi.fn(),
  saveBanner: vi.fn(),
  deleteBanner: vi.fn(),
  reorderBanners: vi.fn(),
  showSuccessToast: vi.fn(),
  showErrorToast: vi.fn(),
}));

vi.mock("@/pages/platform-admin/platform-admin.service", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@/pages/platform-admin/platform-admin.service")>()),
  platformAdminService: {
    getBanners: h.getBanners,
    getBanner: h.getBanner,
    saveBanner: h.saveBanner,
    deleteBanner: h.deleteBanner,
    reorderBanners: h.reorderBanners,
  },
}));
vi.mock("@/hooks/use-toast", () => ({
  showSuccessToast: h.showSuccessToast,
  showErrorToast: h.showErrorToast,
}));

import { PlatformBannersPage } from "@/pages/platform-admin/banners/platform-banners-page";

const banner = (overrides: Record<string, unknown> = {}) => ({
  id: "b-1",
  name: "Maintenance",
  message: "We are down on Saturday",
  type: "Warning",
  isClosable: true,
  allApps: true,
  apps: [],
  startsAt: null,
  endsAt: null,
  isEnabled: true,
  hasDetails: false,
  autoOpen: false,
  order: 0,
  version: 1,
  status: "Live",
  lastUpdatedDate: "2026-12-14T10:00:00Z",
  ...overrides,
});

const list = (banners: unknown[]) => ({ isSuccess: true, totalCount: banners.length, banners });

const httpError = (status: number) =>
  Object.assign(new Error(`HTTP ${status}`), { status, errors: {} });

const renderPage = () => {
  const Wrapper = createWrapper();
  return render(
    <Wrapper>
      <MemoryRouter initialEntries={["/app/env-1/platform-admin/banners"]}>
        <Routes>
          <Route path="/app/:itemId/platform-admin/banners" element={<PlatformBannersPage />} />
        </Routes>
      </MemoryRouter>
    </Wrapper>,
  );
};

const rowOf = async (name: string) => {
  const cell = await screen.findByText(name);
  return cell.closest("tr") as HTMLElement;
};

describe("PlatformBannersPage", () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it("lists the banners in order with their columns", async () => {
    h.getBanners.mockResolvedValue(
      list([
        banner(),
        banner({
          id: "b-2",
          name: "Roles update",
          message: "Roles change next week",
          type: "Info",
          allApps: false,
          apps: ["blocks-iam", "blocks-os"],
          startsAt: "2027-01-10T08:00:00Z",
          endsAt: "2027-01-12T18:30:00Z",
          hasDetails: true,
          status: "Scheduled",
          order: 1,
        }),
      ]),
    );

    renderPage();

    const first = await rowOf("Maintenance");
    expect(within(first).getByText("1")).toBeTruthy();
    expect(within(first).getByText("We are down on Saturday")).toBeTruthy();
    expect(within(first).getByText("Warning")).toBeTruthy();
    expect(within(first).getByText("All apps")).toBeTruthy();
    expect(within(first).getByText("As soon as it is on")).toBeTruthy();
    expect(within(first).getByText("No end date")).toBeTruthy();
    expect(within(first).getByText("Live")).toBeTruthy();

    const second = await rowOf("Roles update");
    expect(within(second).getByText("With details window")).toBeTruthy();
    // Chips in the app order, whatever order the server stored them in.
    const chips = ["Blocks OS", "IAM"].map((name) => within(second).getByText(name));
    expect(
      chips[0].compareDocumentPosition(chips[1]) & Node.DOCUMENT_POSITION_FOLLOWING,
    ).toBeTruthy();
    expect(within(second).getByText("10 Jan 2027, 08:00")).toBeTruthy();
    expect(within(second).getByText("to 12 Jan 2027, 18:30")).toBeTruthy();
    expect(within(second).getAllByText("Scheduled").length).toBeGreaterThan(0);
  });

  it("filters by status and counts each filter", async () => {
    h.getBanners.mockResolvedValue(
      list([
        banner(),
        banner({ id: "b-2", name: "Draft", isEnabled: false, status: "Off" }),
        banner({ id: "b-3", name: "Old", status: "Ended", endsAt: "2026-01-01T00:00:00Z" }),
      ]),
    );
    renderPage();
    await rowOf("Maintenance");

    expect(screen.getByRole("button", { name: "All (3)" }).getAttribute("aria-pressed")).toBe(
      "true",
    );
    expect(screen.getByRole("button", { name: "Live now (1)" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "Scheduled (0)" })).toBeTruthy();

    await userEvent.click(screen.getByRole("button", { name: "Off (1)" }));

    expect(screen.getByText("Draft")).toBeTruthy();
    expect(screen.queryByText("Maintenance")).toBeNull();

    await userEvent.click(screen.getByRole("button", { name: "Scheduled (0)" }));
    expect(await screen.findByText("No banners here.")).toBeTruthy();
  });

  it("shows how many banners each app shows now, and 3 of n past the limit", async () => {
    h.getBanners.mockResolvedValue(
      list([
        banner({ id: "a" }),
        banner({ id: "b", name: "Two" }),
        banner({ id: "c", name: "Three" }),
        banner({ id: "d", name: "Four", allApps: false, apps: ["blocks-iam"] }),
        banner({
          id: "e",
          name: "Off one",
          isEnabled: false,
          status: "Off",
          allApps: false,
          apps: ["blocks-studio"],
        }),
      ]),
    );
    renderPage();
    await rowOf("Maintenance");

    const showing = screen.getByText("Showing now").closest("section, div") as HTMLElement;
    expect(within(showing.parentElement as HTMLElement).getByText("3 of 4 shown")).toBeTruthy();
    expect(within(showing.parentElement as HTMLElement).getAllByText("3 banners")).toHaveLength(5);
  });

  it("disables the arrows at the ends and saves a new order", async () => {
    h.getBanners.mockResolvedValue(
      list([banner(), banner({ id: "b-2", name: "Second", order: 1 })]),
    );
    h.reorderBanners.mockResolvedValue({ isSuccess: true });
    renderPage();
    await rowOf("Maintenance");

    expect(screen.getByRole("button", { name: "Move Maintenance up" })).toHaveProperty(
      "disabled",
      true,
    );
    expect(screen.getByRole("button", { name: "Move Second down" })).toHaveProperty(
      "disabled",
      true,
    );

    await userEvent.click(screen.getByRole("button", { name: "Move Second up" }));

    await waitFor(() => expect(h.reorderBanners).toHaveBeenCalledWith(["b-2", "b-1"]));
    expect(h.showSuccessToast).toHaveBeenCalledWith({
      description: "Order saved. Users see the new order within about 5 minutes.",
    });
    await waitFor(() => expect(h.getBanners).toHaveBeenCalledTimes(2));
  });

  it("reloads the list when the order changed meanwhile", async () => {
    h.getBanners.mockResolvedValue(list([banner(), banner({ id: "b-2", name: "Second" })]));
    h.reorderBanners.mockRejectedValue(httpError(409));
    renderPage();
    await rowOf("Maintenance");

    await userEvent.click(screen.getByRole("button", { name: "Move Maintenance down" }));

    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith(
        expect.objectContaining({
          errors: "The list changed while you were moving banners. It has been reloaded.",
        }),
      ),
    );
    await waitFor(() => expect(h.getBanners).toHaveBeenCalledTimes(2));
  });

  it("turns a banner off through Get and Save with the version read", async () => {
    h.getBanners.mockResolvedValue(list([banner()]));
    h.getBanner.mockResolvedValue({
      isSuccess: true,
      banner: { ...banner(), details: null, createdDate: null },
    });
    h.saveBanner.mockResolvedValue({
      isSuccess: true,
      banner: { ...banner(), isEnabled: false, status: "Off", version: 8, details: null },
    });
    renderPage();
    await rowOf("Maintenance");

    await userEvent.click(screen.getByRole("switch", { name: "Show Maintenance to users" }));

    await waitFor(() =>
      expect(h.saveBanner).toHaveBeenCalledWith(
        expect.objectContaining({ id: "b-1", version: 1, isEnabled: false }),
      ),
    );
    expect(h.showSuccessToast).toHaveBeenCalledWith({
      description: "“Maintenance” is off. Users stop seeing it within about 5 minutes.",
    });
  });

  it("saves nothing when the banner changed since the list was read, and reloads", async () => {
    h.getBanners.mockResolvedValue(list([banner()]));
    h.getBanner.mockResolvedValue({
      isSuccess: true,
      banner: { ...banner(), isEnabled: false, version: 2, details: null },
    });
    renderPage();
    await rowOf("Maintenance");

    await userEvent.click(screen.getByRole("switch", { name: "Show Maintenance to users" }));

    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith(
        expect.objectContaining({
          errors: "Someone else changed this banner. The list has been reloaded.",
        }),
      ),
    );
    expect(h.saveBanner).not.toHaveBeenCalled();
    await waitFor(() => expect(h.getBanners).toHaveBeenCalledTimes(2));
  });

  it("says when it turned one on", async () => {
    h.getBanners.mockResolvedValue(list([banner({ isEnabled: false, status: "Off" })]));
    h.getBanner.mockResolvedValue({
      isSuccess: true,
      banner: { ...banner(), isEnabled: false, details: null },
    });
    h.saveBanner.mockResolvedValue({ isSuccess: true, banner: { ...banner(), details: null } });
    renderPage();
    await rowOf("Maintenance");

    await userEvent.click(screen.getByRole("switch", { name: "Show Maintenance to users" }));

    await waitFor(() =>
      expect(h.showSuccessToast).toHaveBeenCalledWith({ description: "“Maintenance” is on." }),
    );
  });

  it.each([
    [409, "Someone else changed this banner. The list has been reloaded."],
    [404, "This banner no longer exists. The list has been reloaded."],
    [500, "Could not change the banner. Try again."],
  ])("explains a failed switch (%s)", async (status, message) => {
    h.getBanners.mockResolvedValue(list([banner()]));
    h.getBanner.mockResolvedValue({ isSuccess: true, banner: { ...banner(), details: null } });
    h.saveBanner.mockRejectedValue(httpError(status));
    renderPage();
    await rowOf("Maintenance");

    await userEvent.click(screen.getByRole("switch", { name: "Show Maintenance to users" }));

    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith(expect.objectContaining({ errors: message })),
    );
  });

  it("deletes after the confirmation", async () => {
    h.getBanners.mockResolvedValueOnce(list([banner()])).mockResolvedValue(list([]));
    h.deleteBanner.mockResolvedValue({ isSuccess: true });
    renderPage();
    await rowOf("Maintenance");

    await userEvent.click(screen.getByRole("button", { name: "Delete Maintenance" }));
    const dialog = await screen.findByRole("alertdialog").catch(() => screen.getByRole("dialog"));
    expect(within(dialog).getByText("Delete this banner?")).toBeTruthy();
    expect(
      within(dialog).getByText(
        "“Maintenance” is removed for good. Users stop seeing it within about 5 minutes.",
      ),
    ).toBeTruthy();
    await userEvent.click(within(dialog).getByRole("button", { name: "Delete" }));

    await waitFor(() => expect(h.deleteBanner).toHaveBeenCalledWith("b-1"));
    expect(h.showSuccessToast).toHaveBeenCalledWith({ description: "Banner deleted." });
    expect(await screen.findByText("No banners here.")).toBeTruthy();
  });

  it("keeps the banner when the dialog is cancelled", async () => {
    h.getBanners.mockResolvedValue(list([banner()]));
    renderPage();
    await rowOf("Maintenance");

    await userEvent.click(screen.getByRole("button", { name: "Delete Maintenance" }));
    await userEvent.click(await screen.findByRole("button", { name: "Cancel" }));

    expect(h.deleteBanner).not.toHaveBeenCalled();
  });

  it("explains a failed delete", async () => {
    h.getBanners.mockResolvedValue(list([banner()]));
    h.deleteBanner.mockRejectedValue(httpError(500));
    renderPage();
    await rowOf("Maintenance");

    await userEvent.click(screen.getByRole("button", { name: "Delete Maintenance" }));
    await userEvent.click(await screen.findByRole("button", { name: "Delete" }));

    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith(
        expect.objectContaining({ errors: "Could not delete the banner. Try again." }),
      ),
    );
  });

  it("links New banner and each Edit to the editor", async () => {
    h.getBanners.mockResolvedValue(list([banner()]));
    renderPage();
    await rowOf("Maintenance");

    expect(screen.getByRole("link", { name: "New banner" }).getAttribute("href")).toBe(
      "/app/env-1/platform-admin/banners/new",
    );
    expect(screen.getByRole("link", { name: "Edit Maintenance" }).getAttribute("href")).toBe(
      "/app/env-1/platform-admin/banners/b-1",
    );
  });

  it("shows an empty list", async () => {
    h.getBanners.mockResolvedValue(list([]));
    renderPage();

    expect(await screen.findByText("No banners here.")).toBeTruthy();
  });

  it("offers Try again when the list cannot be loaded", async () => {
    h.getBanners.mockRejectedValueOnce(httpError(500)).mockResolvedValue(list([banner()]));
    renderPage();

    expect(await screen.findByText("Could not load banners")).toBeTruthy();
    await userEvent.click(screen.getByRole("button", { name: "Try again" }));

    expect(await screen.findByText("Maintenance")).toBeTruthy();
  });
});
