import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({
  updateStatus: vi.fn(),
  deleteProvider: vi.fn(),
  showErrorToast: vi.fn(),
  showSuccessToast: vi.fn(),
}));

vi.mock("@seliseblocks/genesis-os", async (importOriginal) => {
  const Passthrough = ({ children }: { children?: React.ReactNode }) => <>{children}</>;
  return {
    ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
    Tooltip: Passthrough,
    TooltipTrigger: Passthrough,
    TooltipContent: Passthrough,
    TooltipProvider: Passthrough,
    useProjectStore: () => ({ selectedProject: { tenantId: "tenant-1" } }),
  };
});
vi.mock("@blocks-idp/settings/utils/auth-config-form", () => ({
  getBlocksIamBaseUrl: () => "https://iam.test",
}));
vi.mock("@/hooks/use-toast", () => ({
  showErrorToast: h.showErrorToast,
  showSuccessToast: h.showSuccessToast,
}));
vi.mock("@blocks-idp/authentication/hooks/use-identity-provider", () => ({
  useUpdateIdentityProviderStatus: () => ({ mutateAsync: h.updateStatus, isPending: false }),
  useDeleteIdentityProvider: () => ({ mutateAsync: h.deleteProvider, isPending: false }),
}));
vi.mock("./identity-provider-form-dialog", () => ({
  IdentityProviderFormDialog: ({ open }: { open: boolean }) => (
    <div data-testid="idp-form" data-open={String(open)} />
  ),
}));

import { ProviderEntryItem } from "./identity-provider-entry-item";
import { WithGrants } from "@/test-utils/test-providers/feature-access";
import type { IdentityProvider } from "@blocks-idp/authentication/models/identity-provider.model";

const provider = {
  itemId: "idp-1",
  providerType: "byos",
  provider: "okta-prod",
  displayName: "Okta Prod",
  isActive: true,
  clientId: "client-1",
  clientSecret: "secret-1",
  issuer: "https://issuer",
  scope: "openid",
  createdDate: "2024-03-01T00:00:00Z",
  initialRoles: ["user"],
  initialPermissions: [],
} as unknown as IdentityProvider;

const LOGIN_REDIRECT_URI = "https://iam.test/oidc/google/callback/tenant-1";
const MISSING_WARNING = "login-redirect-uri-missing";

describe("ProviderEntryItem", () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  const social = (redirectUris: string[]) =>
    ({
      ...provider,
      providerType: "social",
      provider: "google",
      displayName: "Google",
      redirectUris,
    }) as unknown as IdentityProvider;

  it("warns when a social provider lacks the IAM login redirect URI", async () => {
    const user = userEvent.setup();
    render(
      <ul>
        <ProviderEntryItem item={social(["https://other/cb"])} />
      </ul>,
    );
    expect(screen.getByTestId(MISSING_WARNING)).toBeTruthy();
    await user.click(screen.getByText("Google"));
    expect(screen.getByText("IAM login redirect URI")).toBeTruthy();
    expect(screen.getByText(LOGIN_REDIRECT_URI)).toBeTruthy();
  });

  it("shows no warning when the IAM login redirect URI is listed", () => {
    render(
      <ul>
        <ProviderEntryItem item={social([LOGIN_REDIRECT_URI])} />
      </ul>,
    );
    expect(screen.queryByTestId(MISSING_WARNING)).toBeNull();
  });

  it("shows no warning or login redirect URI for a non-social provider", () => {
    render(
      <ul>
        <ProviderEntryItem item={provider} />
      </ul>,
    );
    expect(screen.queryByTestId(MISSING_WARNING)).toBeNull();
  });

  it("renders the entry's name and provider key", () => {
    render(
      <ul>
        <ProviderEntryItem item={provider} />
      </ul>,
    );
    expect(screen.getByText("Okta Prod")).toBeTruthy();
    expect(screen.getByText("okta-prod")).toBeTruthy();
  });

  it("expands to show KV details when clicked", async () => {
    const user = userEvent.setup();
    render(
      <ul>
        <ProviderEntryItem item={provider} />
      </ul>,
    );
    expect(screen.queryByText("Client Id")).toBeNull();
    await user.click(screen.getByText("Okta Prod"));
    expect(screen.getByText("Client Id")).toBeTruthy();
    expect(screen.getByText("Issuer URL")).toBeTruthy();
  });

  it("can start expanded", () => {
    render(
      <ul>
        <ProviderEntryItem item={provider} defaultExpanded />
      </ul>,
    );
    expect(screen.getByText("Client Id")).toBeTruthy();
  });

  it("opens the edit dialog", async () => {
    const user = userEvent.setup();
    render(
      <ul>
        <ProviderEntryItem item={provider} />
      </ul>,
    );
    await user.click(screen.getByRole("button", { name: "Edit provider" }));
    expect(screen.getByTestId("idp-form").getAttribute("data-open")).toBe("true");
  });

  it("disables an active provider after confirmation", async () => {
    h.updateStatus.mockResolvedValueOnce({ isSuccess: true });
    const user = userEvent.setup();
    render(
      <ul>
        <ProviderEntryItem item={provider} />
      </ul>,
    );
    await user.click(screen.getByRole("button", { name: "Disable provider" }));
    await user.click(await screen.findByRole("button", { name: "Disable" }));
    await waitFor(() =>
      expect(h.updateStatus).toHaveBeenCalledWith({ id: "idp-1", request: { isActive: false } }),
    );
    expect(h.showSuccessToast).toHaveBeenCalled();
  });

  it("shows an error toast when the status update fails", async () => {
    h.updateStatus.mockResolvedValueOnce({ isSuccess: false, errors: { general: "no" } });
    const user = userEvent.setup();
    render(
      <ul>
        <ProviderEntryItem item={provider} />
      </ul>,
    );
    await user.click(screen.getByRole("button", { name: "Disable provider" }));
    await user.click(await screen.findByRole("button", { name: "Disable" }));
    await waitFor(() => expect(h.showErrorToast).toHaveBeenCalled());
  });

  it("deletes a provider after confirmation", async () => {
    h.deleteProvider.mockResolvedValueOnce({ isSuccess: true });
    const user = userEvent.setup();
    render(
      <ul>
        <ProviderEntryItem item={provider} />
      </ul>,
    );
    await user.click(screen.getByRole("button", { name: "Delete provider" }));
    const buttons = await screen.findAllByRole("button", { name: "Delete" });
    await user.click(buttons[buttons.length - 1]);
    await waitFor(() => expect(h.deleteProvider).toHaveBeenCalledWith("idp-1"));
    expect(h.showSuccessToast).toHaveBeenCalled();
  });

  it("enables an inactive provider", async () => {
    h.updateStatus.mockResolvedValueOnce({ isSuccess: true });
    const user = userEvent.setup();
    render(
      <ul>
        <ProviderEntryItem item={{ ...provider, isActive: false }} />
      </ul>,
    );
    await user.click(screen.getByRole("button", { name: "Enable provider" }));
    await user.click(await screen.findByRole("button", { name: "Enable" }));
    await waitFor(() =>
      expect(h.updateStatus).toHaveBeenCalledWith({ id: "idp-1", request: { isActive: true } }),
    );
  });

  // #414 H6, C8 (story AC2): the stored domains, joined, after the redirect URIs.
  describe("Domains detail", () => {
    it("H6: lists the domains joined by a comma, right after Redirect URI(s)", () => {
      render(
        <ul>
          <ProviderEntryItem
            item={
              {
                ...social(["https://other/cb"]),
                domains: ["e2e-409.example.com", "xn--mller-kva.de"],
              } as IdentityProvider
            }
            defaultExpanded
          />
        </ul>,
      );
      expect(screen.getByText("e2e-409.example.com, xn--mller-kva.de")).toBeTruthy();
      const labels = screen
        .getAllByText(/^(Redirect URI\(s\)|Domains|IAM login redirect URI)$/)
        .map((node) => node.textContent);
      expect(labels).toEqual(["Redirect URI(s)", "Domains", "IAM login redirect URI"]);
    });

    it.each([
      ["absent", undefined],
      ["null", null],
      ["empty", []],
    ])("C8: shows no Domains detail when domains are %s", (_label, domains) => {
      render(
        <ul>
          <ProviderEntryItem
            item={{ ...social(["https://other/cb"]), domains } as IdentityProvider}
            defaultExpanded
          />
        </ul>,
      );
      expect(screen.queryByText("Domains")).toBeNull();
    });
  });
});

describe("ProviderEntryItem access (SPEC37 H13)", () => {
  const renderAs = (grants: string[]) =>
    render(
      <WithGrants grants={grants}>
        <ul>
          <ProviderEntryItem item={provider} />
        </ul>
      </WithGrants>,
    );

  it("view only: no edit, status or delete control", () => {
    renderAs(["identity-providers::view"]);
    expect(screen.queryByRole("button", { name: "Edit provider" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Disable provider" })).toBeNull();
  });

  it("manage brings the controls", () => {
    renderAs(["identity-providers::view", "identity-providers::manage"]);
    expect(screen.getByRole("button", { name: "Edit provider" })).toBeTruthy();
  });
});
