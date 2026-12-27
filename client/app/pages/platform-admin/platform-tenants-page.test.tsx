import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes } from "react-router";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { useImpersonateStore } from "@seliseblocks/genesis-os/store";
import { createWrapper } from "@/test-utils/test-providers/query-client";

const h = vi.hoisted(() => ({
  getTenants: vi.fn(),
  getAccess: vi.fn(),
  renewCertificate: vi.fn(),
  showSuccessToast: vi.fn(),
  showErrorToast: vi.fn(),
}));

vi.mock("@seliseblocks/genesis-os/hooks", () => ({
  useDebounce: (value: unknown) => value,
}));
vi.mock("@/pages/platform-admin/platform-admin.service", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@/pages/platform-admin/platform-admin.service")>()),
  platformAdminService: {
    getAccess: h.getAccess,
    getTenants: h.getTenants,
    renewCertificate: h.renewCertificate,
  },
}));
vi.mock("@/hooks/use-toast", () => ({
  showSuccessToast: h.showSuccessToast,
  showErrorToast: h.showErrorToast,
}));

import { PlatformTenantsPage } from "@/pages/platform-admin/platform-tenants-page";
import { WithGrants } from "@/test-utils/test-providers/feature-access";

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

const renderPage = () => {
  const Wrapper = createWrapper();
  return render(
    <Wrapper>
      <MemoryRouter initialEntries={["/app/env-1/platform-admin/tenants"]}>
        <Routes>
          <Route path="/app/:itemId/platform-admin/tenants" element={<PlatformTenantsPage />} />
        </Routes>
      </MemoryRouter>
    </Wrapper>,
  );
};

const access = (canRenewCertificates: boolean) => ({
  isSuccess: true,
  isPlatformAdmin: true,
  canReadTenants: true,
  canRenewCertificates,
});

describe("PlatformTenantsPage", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.getAccess.mockResolvedValue(access(false));
    // The page only runs inside the root project, once the console has entered it.
    useImpersonateStore.setState({
      isInitialized: true,
      isImpersonated: true,
      impersonatedTenantId: "root-tenant",
      originalTenantId: "root-tenant",
      impersonationError: null,
    });
  });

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

  it("shows the certificate expiry and the days left, flagging expired and expiring ones", async () => {
    h.getTenants.mockResolvedValue(
      page([
        tenant({ certificateExpiresAt: "2028-01-15T10:00:00Z", certificateDaysRemaining: 400 }),
        tenant({ tenantId: "T-2", name: "Soon", certificateDaysRemaining: 12 }),
        tenant({ tenantId: "T-3", name: "Old", certificateDaysRemaining: -3 }),
        tenant({ tenantId: "T-4", name: "Unknown", certificateDaysRemaining: null }),
      ]),
    );

    renderPage();

    expect(await screen.findByText("400 days")).toBeTruthy();
    expect(screen.getByText("Certificate expires")).toBeTruthy();
    expect(screen.getByText("12 days")).toBeTruthy();
    expect(screen.getByText("Expired 3 days ago")).toBeTruthy();
  });

  it("sorts by certificate expiry, soonest first, and flips on a second click", async () => {
    h.getTenants.mockResolvedValue(page([tenant()]));
    renderPage();
    await screen.findByText("Acme");
    expect(h.getTenants).toHaveBeenLastCalledWith(
      expect.objectContaining({ sortBy: "CreatedDate", descending: true }),
    );

    await userEvent.click(screen.getByRole("button", { name: "Sort by Days left" }));
    await waitFor(() =>
      expect(h.getTenants).toHaveBeenLastCalledWith(
        expect.objectContaining({ sortBy: "CertificateExpiry", descending: false, page: 0 }),
      ),
    );

    await userEvent.click(screen.getByRole("button", { name: "Sort by Certificate expires" }));
    await waitFor(() =>
      expect(h.getTenants).toHaveBeenLastCalledWith(
        expect.objectContaining({ sortBy: "CertificateExpiry", descending: true }),
      ),
    );
  });

  it("offers no renew action without the renew permission", async () => {
    h.getTenants.mockResolvedValue(page([tenant()]));
    renderPage();
    await screen.findByText("Acme");

    expect(screen.queryByRole("button", { name: /Renew certificate/ })).toBeNull();
  });

  it("renews a tenant's certificate only after confirmation", async () => {
    h.getAccess.mockResolvedValue(access(true));
    h.getTenants.mockResolvedValue(page([tenant()]));
    h.renewCertificate.mockResolvedValue({
      isSuccess: true,
      tenantId: "T-1",
      certificateExpiresAt: "2028-12-02T10:00:00Z",
      certificateDaysRemaining: 730,
    });
    renderPage();

    await userEvent.click(await screen.findByRole("button", { name: "Renew certificate: Acme" }));
    expect(await screen.findByText("Renew the token certificate of Acme?")).toBeTruthy();
    expect(screen.getByText(/stop working right away/)).toBeTruthy();
    expect(h.renewCertificate).not.toHaveBeenCalled();

    await userEvent.click(screen.getByRole("button", { name: "Renew certificate" }));

    await waitFor(() => expect(h.renewCertificate).toHaveBeenCalledWith("T-1"));
    await waitFor(() =>
      expect(h.showSuccessToast).toHaveBeenCalledWith(
        expect.objectContaining({ title: "Certificate renewed" }),
      ),
    );
  });

  it("warns that renewing the root tenant affects every console user", async () => {
    h.getAccess.mockResolvedValue(access(true));
    h.getTenants.mockResolvedValue(page([tenant({ name: "Blocks Cloud", isRootTenant: true })]));
    renderPage();

    await userEvent.click(
      await screen.findByRole("button", { name: "Renew certificate: Blocks Cloud" }),
    );

    expect(await screen.findByText(/every console user is affected/)).toBeTruthy();
  });

  it("reports a refused renewal", async () => {
    h.getAccess.mockResolvedValue(access(true));
    h.getTenants.mockResolvedValue(page([tenant()]));
    h.renewCertificate.mockRejectedValue({ errors: { TenantId: "Tenant not found." } });
    renderPage();

    await userEvent.click(await screen.findByRole("button", { name: "Renew certificate: Acme" }));
    await userEvent.click(await screen.findByRole("button", { name: "Renew certificate" }));

    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith(
        expect.objectContaining({ title: "Could not renew the certificate" }),
      ),
    );
  });
});

describe("PlatformTenantsPage access (SPEC37 H13)", () => {
  const renderAs = (grants: string[]) => {
    const Wrapper = createWrapper();
    return render(
      <WithGrants grants={grants}>
        <Wrapper>
          <MemoryRouter initialEntries={["/app/env-1/platform-admin/tenants"]}>
            <Routes>
              <Route path="/app/:itemId/platform-admin/tenants" element={<PlatformTenantsPage />} />
            </Routes>
          </MemoryRouter>
        </Wrapper>
      </WithGrants>,
    );
  };

  it("the platform role without tenants::renew: no Renew", async () => {
    h.getAccess.mockResolvedValue(access(true));
    h.getTenants.mockResolvedValue(page([tenant({ name: "Blocks Cloud" })]));
    renderAs(["tenants::view"]);
    expect(await screen.findByText("Blocks Cloud")).toBeTruthy();
    expect(screen.queryByRole("button", { name: /^Renew certificate/ })).toBeNull();
  });

  it("tenants::renew with the platform role brings Renew", async () => {
    h.getAccess.mockResolvedValue(access(true));
    h.getTenants.mockResolvedValue(page([tenant({ name: "Blocks Cloud" })]));
    renderAs(["tenants::view", "tenants::renew"]);
    expect(
      await screen.findByRole("button", { name: "Renew certificate: Blocks Cloud" }),
    ).toBeTruthy();
  });
});
