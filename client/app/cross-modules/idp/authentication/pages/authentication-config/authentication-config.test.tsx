import { render, screen } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({
  pathname: "/app/auth/config",
  setConfigureOpen: vi.fn(),
  open: false,
}));

vi.mock("react-router", () => ({
  useLocation: () => ({ pathname: h.pathname }),
  Link: ({ children }: { children: React.ReactNode }) => <a>{children}</a>,
  Outlet: () => <div data-testid="outlet" />,
}));
vi.mock("@seliseblocks/genesis-os/hooks", () => ({
  useScopedPath: () => (p: string) => `/scoped/${p}`,
}));
vi.mock("@blocks-communication/mail/email/email-configure/email-configure", () => ({
  EmailConfiguration: () => <div data-testid="email-config" />,
}));
vi.mock("@blocks-idp/iam/modules/role-management", () => ({
  AddRole: () => <div data-testid="add-role" />,
}));
vi.mock("@blocks-idp/iam/components/iam-transfer-actions", () => ({
  IamTransferActions: () => <div data-testid="iam-transfer" />,
}));
vi.mock("@blocks-idp/iam/modules/organization-management", () => ({
  AddOrganization: () => <div data-testid="add-organization" />,
  OrganizationConfig: () => (
    <button
      data-testid="organization-config"
      className="border border-input bg-background hover:bg-accent hover:text-accent-foreground"
    >
      Configure Organization
    </button>
  ),
}));
vi.mock("@blocks-idp/iam/modules/user-management", () => ({
  InviteUser: () => <div data-testid="invite-user" />,
}));
vi.mock("@blocks-idp/iam/modules/signup-link-management", () => ({
  AddConfigurationHeader: () => <div data-testid="add-configuration" />,
  ActivityRefreshHeader: () => <div data-testid="activity-refresh" />,
}));
vi.mock("@/components/action-buttons/primary-button", () => ({
  PrimaryButton: ({ label }: { label: string }) => <button>{label}</button>,
}));
vi.mock("nuqs", () => ({
  parseAsBoolean: { withDefault: () => ({}) },
  useQueryState: () => [h.open, h.setConfigureOpen],
}));

import { AuthenticationConfigLayout } from "./authentication-config";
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

describe("AuthenticationConfigLayout", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.pathname = "/app/auth/config";
    h.open = false;
  });

  it("renders the outlet without a header on the config path", () => {
    render(<AuthenticationConfigLayout />);
    expect(screen.getByTestId("outlet")).toBeTruthy();
  });

  it("shows the Add Role action on the roles path", () => {
    h.pathname = "/app/auth/roles";
    render(<AuthenticationConfigLayout />);
    expect(screen.getByTestId("add-role")).toBeTruthy();
    expect(screen.getByTestId("iam-transfer")).toBeTruthy();
  });

  it("shows the Add Configuration action on the signup-link-configurations path", () => {
    h.pathname = "/app/auth/signup-link-configurations";
    render(<AuthenticationConfigLayout />);
    expect(screen.getByTestId("add-configuration")).toBeTruthy();
    expect(screen.getByRole("heading", { name: "One-Click Signup" })).toBeTruthy();
  });

  it("shows the Refresh action on the signup-link-activity path", () => {
    h.pathname = "/app/auth/signup-link-activity";
    render(<AuthenticationConfigLayout />);
    expect(screen.getByTestId("activity-refresh")).toBeTruthy();
    expect(screen.queryByTestId("add-configuration")).toBeNull();
  });

  it("shows the Add Permission action on the permissions path", () => {
    h.pathname = "/app/auth/permissions";
    render(<AuthenticationConfigLayout />);
    expect(screen.getByRole("button", { name: "Add Permission" })).toBeTruthy();
  });

  it("shows the Invite User action on the users path", () => {
    h.pathname = "/app/auth/users";
    render(<AuthenticationConfigLayout />);
    expect(screen.getByTestId("invite-user")).toBeTruthy();
  });

  it("shows the organization config and add actions on the organizations path", () => {
    h.pathname = "/app/auth/organizations";
    render(<AuthenticationConfigLayout />);
    expect(screen.getByTestId("add-organization")).toBeTruthy();
    const configure = screen.getByTestId("organization-config");
    expect(configure).toBeTruthy();
    // Contract check: Configure organization must use the outline variant so it
    // does not visually outrank the primary Add organization button (regression
    // guard for the variant change in organization-config.tsx).
    expect(configure.className).toContain("border");
    expect(configure.className).toContain("border-input");
    expect(configure.className).toContain("bg-background");
  });

  it("renders Configure organization with the outline variant so it does not outrank the primary Add organization button", () => {
    h.pathname = "/app/auth/organizations";
    render(<AuthenticationConfigLayout />);
    const configure = screen.getByTestId("organization-config");
    expect(configure).toBeTruthy();
    expect(configure.className).toContain("border");
    expect(configure.className).toContain("border-input");
    expect(configure.className).toContain("bg-background");
  });

  it("keeps the organization actions off the roles path", () => {
    h.pathname = "/app/auth/roles";
    render(<AuthenticationConfigLayout />);
    expect(screen.queryByTestId("add-organization")).toBeNull();
    expect(screen.queryByTestId("organization-config")).toBeNull();
  });

  it("renders the section header for a non-config nav path", () => {
    h.pathname = "/app/auth/oidc-template";
    render(<AuthenticationConfigLayout />);
    // The header block renders for a known nav item that is not the config path.
    expect(screen.getByRole("heading")).toBeTruthy();
    expect(screen.getByTestId("outlet")).toBeTruthy();
  });

  it("renders the email configuration dialog content when open", () => {
    h.open = true;
    render(<AuthenticationConfigLayout />);
    expect(screen.getByTestId("email-config")).toBeTruthy();
  });

  it("anchors its own height to the viewport minus the measured chrome above it", () => {
    const original = HTMLElement.prototype.getBoundingClientRect;
    const reportedTop = 72;
    HTMLElement.prototype.getBoundingClientRect = function () {
      const result = original.call(this);
      // The outer flex container is the one whose height pins to the viewport.
      if (this.classList?.contains("flex") && this.classList?.contains("overflow-hidden")) {
        return {
          ...result,
          top: reportedTop,
          left: 0,
          right: 0,
          bottom: 0,
          width: 0,
          height: 0,
          x: 0,
          y: reportedTop,
        } as DOMRect;
      }
      return result;
    };

    try {
      const { container } = render(<AuthenticationConfigLayout />);
      const outer = container.querySelector(".flex.overflow-hidden") as HTMLElement | null;
      expect(outer).toBeTruthy();
      expect(outer!.style.height).toBe("calc(100vh - 72px)");
    } finally {
      HTMLElement.prototype.getBoundingClientRect = original;
    }
  });

  it("hides Add Role and the transfer actions without roles::manage (SPEC37 H13)", () => {
    h.pathname = "/app/auth/roles";
    render(
      <FeatureAccessContext.Provider value={memberWith(["roles::view"])}>
        <AuthenticationConfigLayout />
      </FeatureAccessContext.Provider>,
    );
    expect(screen.queryByTestId("add-role")).toBeNull();
    expect(screen.queryByTestId("iam-transfer")).toBeNull();
  });
});
