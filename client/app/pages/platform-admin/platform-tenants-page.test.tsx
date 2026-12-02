import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { createWrapper } from "@/test-utils/test-providers/query-client";

const h = vi.hoisted(() => ({ getTenants: vi.fn() }));

vi.mock("@seliseblocks/genesis-os/hooks", () => ({
  useDebounce: (value: unknown) => value,
}));
vi.mock("@/pages/platform-admin/platform-admin.service", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@/pages/platform-admin/platform-admin.service")>()),
  platformAdminService: { getAccess: vi.fn(), getTenants: h.getTenants },
}));

import { PlatformTenantsPage } from "@/pages/platform-admin/platform-tenants-page";

const tenant = (overrides: Record<string, unknown> = {}) => ({
  tenantId: "T-1",
  name: "Acme",
  environment: "prod",
  tenantGroupId: "grp-1",
  isDisabled: false,
  isRootTenant: false,
  domains: ["acme.example.com"],
  createdDate: "2026-11-30T10:00:00Z",
  createdBy: "u-1",
  ...overrides,
});

const page = (tenants: unknown[], totalCount = tenants.length) => ({
  isSuccess: true,
  tenants,
  totalCount,
  page: 0,
  pageSize: 20,
});

const renderPage = () => render(<PlatformTenantsPage />, { wrapper: createWrapper() });

describe("PlatformTenantsPage", () => {
  beforeEach(() => vi.clearAllMocks());

  it("lists the first page of tenants with their safe fields", async () => {
    h.getTenants.mockResolvedValue(
      page(
        [
          tenant(),
          tenant({
            tenantId: "T-2",
            name: "Blocks Cloud",
            isRootTenant: true,
            isDisabled: true,
            domains: [],
          }),
        ],
        2,
      ),
    );

    renderPage();

    expect(await screen.findByText("Acme")).toBeTruthy();
    expect(screen.getByText("T-1")).toBeTruthy();
    expect(screen.getByText("acme.example.com")).toBeTruthy();
    expect(screen.getByText("Blocks Cloud")).toBeTruthy();
    expect(screen.getByText("Root")).toBeTruthy();
    expect(screen.getByText("Disabled")).toBeTruthy();
    expect(h.getTenants).toHaveBeenCalledWith(expect.objectContaining({ page: 0, pageSize: 20 }));
  });

  it("searches from the first page", async () => {
    h.getTenants.mockResolvedValue(page([tenant()]));
    renderPage();
    await screen.findByText("Acme");

    await userEvent.type(screen.getAllByRole("textbox")[0], "acme");

    await waitFor(() =>
      expect(h.getTenants).toHaveBeenLastCalledWith(
        expect.objectContaining({ page: 0, search: "acme" }),
      ),
    );
  });

  it("says so when no tenant matches", async () => {
    h.getTenants.mockResolvedValue(page([]));

    renderPage();

    expect(await screen.findByText("No tenants found")).toBeTruthy();
  });

  it("says so when the list cannot be loaded", async () => {
    h.getTenants.mockRejectedValue(new Error("403"));

    renderPage();

    expect(await screen.findByText("Could not load tenants")).toBeTruthy();
  });
});
