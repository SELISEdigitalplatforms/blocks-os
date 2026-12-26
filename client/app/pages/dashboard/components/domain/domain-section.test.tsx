import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { IDomain } from "@/models/project.model";
import type {
  IDomainCertificateItem,
  IDomainCertificatesResponse,
} from "@/models/domain-certificate.model";

const { certificates } = vi.hoisted(() => ({
  certificates: {
    current: {} as {
      data?: IDomainCertificatesResponse;
      isError?: boolean;
      isLoading?: boolean;
    },
  },
}));

vi.mock("@/hooks/use-domain-certificates", () => ({
  useDomainCertificates: () => certificates.current,
  useRecheckDomainCertificates: () => ({ mutate: vi.fn(), isPending: false }),
}));
vi.mock("@/hooks/use-domain-setup", () => ({
  useDomainSetupGuide: () => ({ data: { applications: [] }, isLoading: false }),
  useProjectTenantId: () => ({ isInitialized: true, tenantId: "PROJECT-1" }),
}));
vi.mock("@/hooks/use-project", () => ({
  useUpdateProject: () => ({ mutateAsync: vi.fn(), isPending: false }),
}));
vi.mock("@seliseblocks/genesis-os/components", () => ({
  Button: ({ children, ...props }: React.ComponentProps<"button">) => (
    <button type="button" {...props}>
      {children}
    </button>
  ),
  DashboardSectionCard: ({
    title,
    headerRight,
    children,
  }: {
    title: string;
    headerRight: ReactNode;
    children: ReactNode;
  }) => (
    <div>
      <h2>{title}</h2>
      <div data-testid="header-right">{headerRight}</div>
      {children}
    </div>
  ),
  CopyToClipboardButton: ({ children }: { children: ReactNode }) => <>{children}</>,
  RenderConditionally: ({ condition, children }: { condition: boolean; children: ReactNode }) =>
    condition ? <>{children}</> : null,
}));
vi.mock("./domain-form-dialog", () => ({
  DomainFormDialog: ({ open }: { open: boolean }) => (
    <div data-testid="domain-form" data-open={String(open)} />
  ),
}));
vi.mock("../domain-setup", () => ({ DomainSetupDialog: () => null }));

import { DomainsSection } from "./domain-section";
import { accessFromGrants, type FeatureAccess } from "@/lib/feature-access/feature-access";
import { FeatureAccessContext } from "@/lib/feature-access/feature-access-context";

const memberWith = (grants: string[]): FeatureAccess => ({
  status: "ready",
  isOwner: false,
  ownerName: null,
  environment: "prod",
  retry: () => undefined,
  ...accessFromGrants(grants, false),
});

const domains = Array.from({ length: 7 }, (_item, index) => ({
  domain: `domain-${index + 1}.com`,
  isDomainVerified: true,
  domainType: "Custom",
  cookieDomain: `.domain-${index + 1}.com`,
})) as unknown as IDomain[];

const item = (domain: string, state: IDomainCertificateItem["state"]): IDomainCertificateItem => {
  const certificate = {
    host: domain,
    state,
    problem: null,
    expiresAt: "2026-12-13T00:00:00Z",
    daysRemaining: 3,
    issuer: "Let's Encrypt",
    servedFor: null,
    checkedAt: "2026-12-10T11:48:00Z",
  };
  return {
    domain,
    state,
    domainCertificate: certificate,
    apiCertificate: { ...certificate, host: `blocksapi.${domain}`, state: "valid" },
  };
};

const answer = (items: IDomainCertificateItem[]): IDomainCertificatesResponse => ({
  isSuccess: true,
  errors: null,
  warningDays: 5,
  domains: items,
});

describe("DomainsSection certificates", () => {
  beforeEach(() => {
    certificates.current = {};
  });

  it("shows the pill before Add Domain when a certificate needs attention (H6)", () => {
    certificates.current = { data: answer([item("domain-7.com", "expiring")]) };
    render(<DomainsSection applications={domains} />);

    const buttons = Array.from(screen.getByTestId("header-right").querySelectorAll("button"));
    expect(buttons.map((button) => button.textContent)).toEqual([
      "1 certificate needs attention",
      "Add Domain",
    ]);
  });

  it("shows no pill while nothing needs attention or nothing is loaded (H13, C13)", () => {
    certificates.current = { data: answer([item("domain-1.com", "valid")]) };
    const { unmount } = render(<DomainsSection applications={domains} />);
    expect(screen.queryByRole("button", { name: /need/ })).toBeNull();
    unmount();

    certificates.current = { isError: true };
    render(<DomainsSection applications={domains} />);
    expect(screen.queryByRole("button", { name: /need/ })).toBeNull();
    expect(
      screen.getAllByRole("button", { name: /couldn't check the certificates right now/ }),
    ).toHaveLength(5);
  });

  it("treats a refused answer like a failed one", () => {
    certificates.current = {
      data: { ...answer([]), isSuccess: false, errors: { project_not_found: "x" } },
    };
    render(<DomainsSection applications={domains} />);
    expect(
      screen.getAllByRole("button", { name: /couldn't check the certificates right now/ }),
    ).toHaveLength(5);
  });

  it("shows spinners while the first answer is pending (C12)", () => {
    certificates.current = { isLoading: true };
    render(<DomainsSection applications={domains} />);
    expect(screen.getAllByTestId("certificate-lock-pending")).toHaveLength(5);
  });

  it("takes Show to the row on another page and opens its lock (H9)", async () => {
    const user = userEvent.setup();
    certificates.current = { data: answer([item("domain-7.com", "expiring")]) };
    render(<DomainsSection applications={domains} />);

    await user.click(screen.getByRole("button", { name: "1 certificate needs attention" }));
    await user.click(screen.getByRole("button", { name: "Show on page 2: domain-7.com" }));

    await waitFor(() =>
      expect(screen.getByRole("dialog", { name: "Certificates for domain-7.com" })).toBeTruthy(),
    );
    expect(screen.queryByRole("dialog", { name: "Certificates that need attention" })).toBeNull();
  });

  it("without Set up domains: no Add domain (SPEC37 Appendix B)", () => {
    render(
      <FeatureAccessContext.Provider value={memberWith([])}>
        <DomainsSection applications={domains} />
      </FeatureAccessContext.Provider>,
    );
    expect(screen.queryByRole("button", { name: /Add domain/ })).toBeNull();
  });
});
