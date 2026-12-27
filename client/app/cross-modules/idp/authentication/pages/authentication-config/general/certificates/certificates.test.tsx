import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import React from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { JwtSigningAlgorithm } from "@/cross-modules/identifier/models/third-party-jwt-provider.model";

const h = vi.hoisted(() => ({
  providers: undefined as unknown[] | undefined,
  isLoading: false,
  deleteProvider: vi.fn(),
  saveProvider: vi.fn(),
  uploadCertificate: vi.fn(),
  updateTrust: vi.fn(),
  isTrustPending: false,
  projectData: { data: { isThirdPartyJwtEnabled: false } } as
    | {
        data: { isThirdPartyJwtEnabled: boolean };
      }
    | undefined,
  isProjectLoading: false,
  isProjectError: false,
  /** Query-string values the page starts with, standing in for a deep link. */
  query: {} as Record<string, unknown>,
}));

vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  useProjectStore: () => ({ selectedProject: { tenantId: "tenant-1" } }),
  // The ui-kit tooltip re-exports these, so the mock has to carry them or every row action
  // renders as undefined.
  TooltipProvider: ({ children }: { children: React.ReactNode }) => <>{children}</>,
  Tooltip: ({ children }: { children: React.ReactNode }) => <>{children}</>,
  TooltipTrigger: ({ children }: { children: React.ReactNode }) => <>{children}</>,
  TooltipContent: () => null,
}));
vi.mock("@blocks-idp/authentication/hooks/use-third-party-jwt-provider", () => ({
  useGetThirdPartyJwtProviders: () => ({ data: h.providers, isLoading: h.isLoading }),
  useSaveThirdPartyJwtProvider: () => ({ mutateAsync: h.saveProvider, isPending: false }),
  useDeleteThirdPartyJwtProvider: () => ({ mutateAsync: h.deleteProvider }),
  useUpdateThirdPartyJwtEnabled: () => ({
    mutateAsync: h.updateTrust,
    isPending: h.isTrustPending,
  }),
}));
vi.mock("@/hooks/use-project", () => ({
  useGetProject: () => ({
    data: h.projectData,
    isLoading: h.isProjectLoading,
    isError: h.isProjectError,
  }),
}));
// The provider form reaches for this so an "Others" provider can upload a certificate instead of
// naming a JWKS URL. Unmocked it calls useMutation, which needs a QueryClientProvider this page
// is never rendered inside.
vi.mock("@blocks-storage/hooks/use-storage-file", () => ({
  usePublicCertificateFile: () => ({ mutateAsync: h.uploadCertificate, isPending: false }),
}));
vi.mock("@/hooks/use-toast", () => ({
  showErrorToast: vi.fn(),
  showSuccessToast: vi.fn(),
}));
vi.mock("nuqs", () => {
  const parser = { withDefault: (d: unknown) => ({ defaultValue: d }) };
  return {
    parseAsBoolean: parser,
    parseAsString: parser,
    useQueryState: (key: string, opts: { defaultValue: unknown }) =>
      React.useState(key in h.query ? h.query[key] : opts.defaultValue),
  };
});

import { showErrorToast, showSuccessToast } from "@/hooks/use-toast";
import { Certificates } from "./certificates";
import { WithGrants } from "@/test-utils/test-providers/feature-access";

const provider = {
  itemId: "provider-1",
  key: "auth0-web",
  providerName: "Auth0",
  isActive: true,
  issuer: "https://tenant.us.auth0.com/",
  audiences: ["https://api.example.com"],
  algorithms: [JwtSigningAlgorithm.RS256],
  jwksUrl: "https://tenant.us.auth0.com/.well-known/jwks.json",
  publicCertificatePath: "",
  certificateSubject: "",
  certificateThumbprint: "",
  certificateNotAfter: null,
  hasSigningSecret: false,
  hasCertificatePassword: false,
  cookieKey: "",
  claimsMapping: { userId: "sub", email: "email", userName: "email", name: "name", roles: "" },
};

const trustSwitch = () =>
  screen.getByRole("switch", { name: "Accept tokens from external identity providers" });

describe("Certificates", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.providers = [];
    h.isLoading = false;
    h.deleteProvider = vi.fn().mockResolvedValue({ isSuccess: true });
    h.saveProvider = vi.fn().mockResolvedValue({ isSuccess: true });
    h.uploadCertificate = vi
      .fn()
      .mockResolvedValue({ downloadUrl: "https://cdn.example.com/certificates/tenant-1_3rdparty" });
    h.updateTrust = vi.fn().mockResolvedValue({ isSuccess: true });
    h.isTrustPending = false;
    h.projectData = { data: { isThirdPartyJwtEnabled: false } };
    h.isProjectLoading = false;
    h.isProjectError = false;
    h.query = {};
  });

  it("shows five unconfigured cards and the page-level add when nothing is configured (H12)", async () => {
    render(<Certificates />);

    expect(screen.getAllByText("Not configured")).toHaveLength(5);
    expect(screen.queryByText("No external IdP yet")).toBeNull();

    await userEvent.click(screen.getByRole("button", { name: "Add provider" }));

    await waitFor(() => expect(screen.getByRole("heading", { name: "Add provider" })).toBeTruthy());
  });

  it("falls back to the empty gallery, with no new error state, when the list has no data (C8)", () => {
    h.providers = undefined;
    render(<Certificates />);

    expect(screen.getAllByText("Not configured")).toHaveLength(5);
    expect(screen.getByRole("button", { name: "Add provider" })).toBeTruthy();
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("shows the trust toggle and a gallery-shaped skeleton while loading (H13)", () => {
    h.isLoading = true;
    render(<Certificates />);

    expect(trustSwitch()).toBeTruthy();
    expect(screen.queryByRole("heading", { name: "Supported providers" })).toBeNull();
    expect(document.querySelectorAll(".grid > .p-0")).toHaveLength(5);
  });

  it("opens the form with a card's type picked, and forgets it once closed (H6, C16)", async () => {
    render(<Certificates />);

    await userEvent.click(screen.getByRole("button", { name: "Add Okta" }));
    await waitFor(() => expect(screen.getByRole("heading", { name: "Add provider" })).toBeTruthy());
    const trigger = screen.getByRole("combobox", { name: /provider/i });
    expect(trigger.textContent).toBe("Okta");
    expect(trigger.querySelector("img")?.getAttribute("src")).toBe(
      "/assets/images/okta_symbol.png",
    );

    await userEvent.keyboard("{Escape}");
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());

    // H7: the page-level add starts with nothing picked, right after a preset form was closed.
    await userEvent.click(screen.getByRole("button", { name: "Add provider" }));
    await waitFor(() =>
      expect(screen.getByRole("combobox", { name: /provider/i }).textContent).toBe(
        "Select a provider",
      ),
    );
    await userEvent.keyboard("{Escape}");
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());

    await userEvent.click(screen.getByRole("button", { name: "Add Auth0" }));
    await waitFor(() =>
      expect(screen.getByRole("combobox", { name: /provider/i }).textContent).toBe("Auth0"),
    );
  });

  it("saves the card's stored name from a preset form, which can still be changed (H6)", async () => {
    render(<Certificates />);

    await userEvent.click(screen.getByRole("button", { name: "Add Others" }));
    expect((await screen.findByRole("combobox", { name: /provider/i })).textContent).toBe("Others");

    await userEvent.click(screen.getByRole("combobox", { name: /provider/i }));
    await userEvent.click(await screen.findByRole("option", { name: "Keycloak" }));
    expect(screen.getByRole("combobox", { name: /provider/i }).textContent).toBe("Keycloak");
  });

  it("opens a deep-linked form with nothing picked (H7)", async () => {
    h.query = { editExternalIdp: true };
    render(<Certificates />);

    await waitFor(() =>
      expect(screen.getByRole("combobox", { name: /provider/i }).textContent).toBe(
        "Select a provider",
      ),
    );
    // Submitting it as it stands asks for a provider (Example 5).
    await userEvent.click(
      within(screen.getByRole("dialog")).getByRole("button", { name: "Add provider" }),
    );
    expect(await screen.findByText("Pick a provider")).toBeTruthy();
  });

  it("names the key source of a certificate-backed provider rather than an em dash", () => {
    // Regression: the card read `jwksUrl || "—"`, so a provider validating perfectly well
    // against an uploaded certificate rendered as though nothing had been configured.
    h.providers = [
      {
        ...provider,
        jwksUrl: "",
        publicCertificatePath: "https://cdn.example.com/certificates/tenant-1_3rdparty_p1.crt",
      },
    ];

    render(<Certificates />);

    expect(screen.getByText("Certificate (.crt)")).toBeTruthy();
  });

  it("lists a configured provider with its key source and an add action", () => {
    h.providers = [provider];
    render(<Certificates />);

    // Integration details live on the details page now, so the list shows the key exactly once.
    expect(screen.getAllByText("auth0-web")).toHaveLength(1);
    expect(screen.getByText(provider.issuer)).toBeTruthy();
    expect(screen.getByText(provider.jwksUrl)).toBeTruthy();
    expect(screen.getByRole("button", { name: "Add provider" })).toBeTruthy();
  });

  it("opens claim mapping for the provider whose row was clicked", async () => {
    // Mapping is deliberately not part of the create form: it is picked from a real token here,
    // once the provider exists and can issue one.
    h.providers = [provider];
    render(<Certificates />);

    await userEvent.click(screen.getByRole("button", { name: /Map JWT claim/ }));

    await waitFor(() => expect(screen.getByLabelText("JSON Web Token (JWT)")).toBeTruthy());
    expect(screen.getByText("Mapping table")).toBeTruthy();
  });

  it("opens one provider's details, with the headers a caller has to send", async () => {
    h.providers = [provider];
    render(<Certificates />);

    await userEvent.click(screen.getByRole("button", { name: "View details for auth0-web" }));

    await waitFor(() => expect(screen.getByText("Claim mapping")).toBeTruthy());
    // Each header is offered for copying, which is the part a caller actually needs.
    expect(screen.getByRole("button", { name: "Copy x-blocks-key" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "Copy x-blocks-idp" })).toBeTruthy();
    expect(screen.getByText("Authorization")).toBeTruthy();
    // The sample is copyable as a whole, and carries x-blocks-idp whether or not it is required,
    // so a caller who copies it once does not have to come back and add a header later.
    expect(screen.getByRole("button", { name: "Copy example request" })).toBeTruthy();
    const curl = screen.getByText(/^curl /);
    expect(curl.textContent).toContain("/iam/me");
    expect(curl.textContent).toContain("x-blocks-key: tenant-1");
    expect(curl.textContent).toContain("x-blocks-idp: auth0-web");
  });

  it("disables a provider from the list, once confirmed", async () => {
    h.providers = [provider];
    render(<Certificates />);

    await userEvent.click(screen.getByRole("button", { name: "Disable auth0-web" }));

    // Asked about first: disabling stops every token from this provider being accepted.
    await waitFor(() => expect(screen.getByText("Disable provider")).toBeTruthy());
    expect(h.saveProvider).not.toHaveBeenCalled();

    await userEvent.click(screen.getByRole("button", { name: "Disable", exact: true }));

    await waitFor(() => expect(h.saveProvider).toHaveBeenCalledTimes(1));
    expect(h.saveProvider.mock.calls[0][0]).toMatchObject({
      itemId: "provider-1",
      isActive: false,
      // The save replaces the row, so the fields the toggle does not touch have to ride along.
      issuer: provider.issuer,
      jwksUrl: provider.jwksUrl,
      claimsMapping: provider.claimsMapping,
    });
    // Named by provider: the key comes back masked, so a key-based toast read as "**** disabled".
    expect(showSuccessToast).toHaveBeenCalledWith({ description: "Auth0 provider disabled" });
  });

  it("offers to enable a provider that is off", async () => {
    h.providers = [{ ...provider, isActive: false }];
    render(<Certificates />);

    await userEvent.click(screen.getByRole("button", { name: "Enable auth0-web" }));
    await waitFor(() => expect(screen.getByText("Enable provider")).toBeTruthy());

    await userEvent.click(screen.getByRole("button", { name: "Enable", exact: true }));

    await waitFor(() => expect(h.saveProvider).toHaveBeenCalledTimes(1));
    expect(h.saveProvider.mock.calls[0][0].isActive).toBe(true);
  });

  it("deletes by item id, which is what revokes the stored secret", async () => {
    h.providers = [provider];
    render(<Certificates />);

    await userEvent.click(screen.getByRole("button", { name: "Delete auth0-web" }));

    await waitFor(() => expect(h.deleteProvider).toHaveBeenCalledWith("provider-1"));
    expect(showSuccessToast).toHaveBeenCalledWith({ description: "Auth0 provider removed" });
  });

  it("lists a provider inside its type's card, not as a card of its own", () => {
    h.providers = [provider];
    render(<Certificates />);

    const list = screen.getByRole("list", { name: "Configured Auth0 providers" });
    expect(list.textContent).toContain("auth0-web");
    expect(screen.getByRole("button", { name: "1 configured" })).toBeTruthy();
    expect(screen.getAllByText("Not configured")).toHaveLength(4);
  });

  it("names the details header by catalogue label, with the type's logo (H10)", async () => {
    h.providers = [{ ...provider, providerName: "Azure" }];
    render(<Certificates />);

    await userEvent.click(screen.getByRole("button", { name: "View details for auth0-web" }));

    const header = await screen.findByText("Microsoft Entra ID (Azure AD)", {
      selector: "span.text-base",
    });
    const logo = header.parentElement?.querySelector("img") as HTMLImageElement;
    expect(logo.getAttribute("src")).toBe("/assets/images/azure.png");
    expect(logo.parentElement?.className).not.toContain("bg-white");
  });

  it("puts an Okta details logo in its white box (H10, H17)", async () => {
    h.providers = [{ ...provider, providerName: "okta" }];
    render(<Certificates />);

    await userEvent.click(screen.getByRole("button", { name: "View details for auth0-web" }));

    const header = await screen.findByText("Okta", { selector: "span.text-base" });
    const logo = header.parentElement?.querySelector("img") as HTMLImageElement;
    expect(logo.getAttribute("src")).toBe("/assets/images/okta_symbol.png");
    expect(logo.parentElement?.className).toContain("bg-white");
  });

  it("returns from the details to the gallery, where the page-level add is (C15)", async () => {
    h.providers = [provider];
    render(<Certificates />);

    await userEvent.click(screen.getByRole("button", { name: "View details for auth0-web" }));
    await userEvent.click(await screen.findByRole("button", { name: "All providers" }));

    expect(screen.getByRole("heading", { name: "Supported providers" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "Add provider" })).toBeTruthy();
  });

  it("shows the gallery for a deep link to a provider that is not in the list (C15)", () => {
    h.providers = [provider];
    h.query = { provider: "missing-id" };
    render(<Certificates />);

    expect(screen.getByRole("heading", { name: "Supported providers" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "All providers" })).toBeNull();
  });

  it("keeps the trust toggle and the ambiguity banner above the gallery (H14)", () => {
    // Same issuer, no audiences: the two collapse into one validation, so callers need the header.
    h.providers = [
      { ...provider, audiences: [] },
      { ...provider, itemId: "provider-2", key: "auth0-api", audiences: [] },
    ];
    render(<Certificates />);

    const banner = screen.getByText(/2 providers share an issuer and audience/);
    expect(banner.textContent).toContain("x-blocks-idp");
    const gallery = screen.getByRole("heading", { name: "Supported providers" });
    const before = (a: Node, b: Node) =>
      Boolean(a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING);
    expect(before(trustSwitch(), banner)).toBe(true);
    expect(before(banner, gallery)).toBe(true);
  });

  it("puts the trust switch and the page-level add in one bar above the gallery", () => {
    h.providers = [provider];
    render(<Certificates />);

    const bar = screen.getByRole("button", { name: "Add provider" }).parentElement as HTMLElement;
    expect(bar.contains(trustSwitch())).toBe(true);
    expect(bar.contains(screen.getByRole("heading", { name: "Supported providers" }))).toBe(false);
  });

  it("keeps the page-level add disabled until the provider list has loaded", () => {
    h.isLoading = true;
    render(<Certificates />);

    expect(screen.getByRole("button", { name: "Add provider" })).toHaveProperty("disabled", true);
  });

  it("names toasts by the stored provider name, not the catalogue label (C6, C7)", async () => {
    h.providers = [{ ...provider, providerName: "Azure" }];
    render(<Certificates />);

    await userEvent.click(screen.getByRole("button", { name: "Disable auth0-web" }));
    await userEvent.click(await screen.findByRole("button", { name: "Disable", exact: true }));
    await waitFor(() =>
      expect(showSuccessToast).toHaveBeenCalledWith({ description: "Azure provider disabled" }),
    );

    await userEvent.click(screen.getByRole("button", { name: "Delete auth0-web" }));
    await waitFor(() =>
      expect(showSuccessToast).toHaveBeenCalledWith({ description: "Azure provider removed" }),
    );
  });

  it("reports a failed delete with the fallback message (C6)", async () => {
    h.providers = [provider];
    h.deleteProvider = vi.fn().mockResolvedValue({ isSuccess: false });
    render(<Certificates />);

    await userEvent.click(screen.getByRole("button", { name: "Delete auth0-web" }));

    await waitFor(() =>
      expect(showErrorToast).toHaveBeenCalledWith({ errors: "Could not delete the provider" }),
    );
    expect(showSuccessToast).not.toHaveBeenCalled();
  });

  describe("external IdP trust toggle", () => {
    it("renders unchecked and disabled with helper text when there are no active providers (C1)", () => {
      h.providers = [];
      h.projectData = { data: { isThirdPartyJwtEnabled: false } };
      render(<Certificates />);

      const sw = trustSwitch();
      expect(sw.getAttribute("data-state")).toBe("unchecked");
      expect(sw).toHaveProperty("disabled", true);
      expect(
        screen.getByText("Add an active provider to enable third-party token trust."),
      ).toBeTruthy();
    });

    it("keeps the switch disabled when every provider is inactive (C1)", () => {
      h.providers = [{ ...provider, isActive: false }];
      h.projectData = { data: { isThirdPartyJwtEnabled: false } };
      render(<Certificates />);

      expect(trustSwitch()).toHaveProperty("disabled", true);
    });

    it("reflects stored on/off from Project/Get and enables when an active provider exists (H1/H2)", () => {
      h.providers = [provider];
      h.projectData = { data: { isThirdPartyJwtEnabled: true } };
      render(<Certificates />);

      const sw = trustSwitch();
      expect(sw.getAttribute("data-state")).toBe("checked");
      expect(sw).toHaveProperty("disabled", false);
    });

    it("says how many of the configured providers are active beside the label", () => {
      h.providers = [
        provider,
        { ...provider, itemId: "provider-2", key: "auth0-api", isActive: false },
      ];
      h.projectData = { data: { isThirdPartyJwtEnabled: true } };
      render(<Certificates />);

      expect(screen.getByText("1 of 2 configured providers active")).toBeTruthy();
      expect(
        screen.queryByText("Add an active provider to enable third-party token trust."),
      ).toBeNull();
    });

    it("stays enabled when checked even if active count is zero so trust can be turned off (H3)", () => {
      h.providers = [];
      h.projectData = { data: { isThirdPartyJwtEnabled: true } };
      render(<Certificates />);

      const sw = trustSwitch();
      expect(sw.getAttribute("data-state")).toBe("checked");
      expect(sw).toHaveProperty("disabled", false);
    });

    it("calls updateThirdPartyJwtEnabled and toasts on success (H4/H5)", async () => {
      h.providers = [provider];
      h.projectData = { data: { isThirdPartyJwtEnabled: false } };
      render(<Certificates />);

      await userEvent.click(trustSwitch());

      await waitFor(() => expect(h.updateTrust).toHaveBeenCalledWith(true));
      expect(showSuccessToast).toHaveBeenCalledWith({
        description: "External identity provider trust enabled",
      });
    });

    it("surfaces no_active_provider through the error toast without flipping state (C2)", async () => {
      h.providers = [provider];
      h.projectData = { data: { isThirdPartyJwtEnabled: false } };
      h.updateTrust = vi.fn().mockResolvedValue({
        isSuccess: false,
        errors: { no_active_provider: "No active provider" },
      });
      render(<Certificates />);

      await userEvent.click(trustSwitch());

      await waitFor(() => expect(h.updateTrust).toHaveBeenCalled());
      expect(showErrorToast).toHaveBeenCalledWith({
        errors: { no_active_provider: "No active provider" },
      });
      expect(showSuccessToast).not.toHaveBeenCalled();
      // Still unchecked — server state only (no optimistic flip).
      expect(trustSwitch().getAttribute("data-state")).toBe("unchecked");
    });

    it("disables the switch while project or providers are loading (C3)", () => {
      h.isLoading = true;
      h.isProjectLoading = true;
      render(<Certificates />);

      expect(trustSwitch()).toHaveProperty("disabled", true);
    });

    it("shows an error state for the switch row when Project/Get fails (C4)", () => {
      h.providers = [provider];
      h.isProjectError = true;
      h.projectData = undefined;
      render(<Certificates />);

      expect(screen.getByRole("alert").textContent).toMatch(
        /Could not load third-party token trust/,
      );
      // Provider list still renders independently.
      expect(screen.getAllByText("auth0-web").length).toBeGreaterThan(0);
    });

    it("ignores further clicks while a change is saving, without greying out (H6)", async () => {
      h.providers = [provider];
      h.projectData = { data: { isThirdPartyJwtEnabled: false } };
      h.isTrustPending = true;
      render(<Certificates />);

      const sw = trustSwitch();
      expect(sw.getAttribute("aria-busy")).toBe("true");
      await userEvent.click(sw);
      expect(h.updateTrust).not.toHaveBeenCalled();
    });

    it("moves on click and returns to the stored value when the change is refused", async () => {
      h.providers = [provider];
      h.projectData = { data: { isThirdPartyJwtEnabled: false } };
      let settle!: (value: unknown) => void;
      h.updateTrust = vi.fn(() => new Promise((resolve) => (settle = resolve)));
      render(<Certificates />);

      await userEvent.click(trustSwitch());
      // Shows the requested position straight away instead of sitting still until the response.
      expect(trustSwitch().getAttribute("data-state")).toBe("checked");

      settle({ isSuccess: false, errors: "Refused" });
      await waitFor(() => expect(trustSwitch().getAttribute("data-state")).toBe("unchecked"));
      expect(showSuccessToast).not.toHaveBeenCalled();
    });
  });
});

describe("Certificates access (SPEC37 H13)", () => {
  beforeEach(() => {
    h.providers = [];
    h.isProvidersLoading = false;
    h.projectData = { data: { isThirdPartyJwtEnabled: false } };
    h.isProjectLoading = false;
    h.isProjectError = false;
    h.query = {};
  });

  it("view only: no Add provider and the trust switch is locked", () => {
    render(
      <WithGrants grants={["external-idp::view"]}>
        <Certificates />
      </WithGrants>,
    );
    expect(screen.queryByRole("button", { name: "Add provider" })).toBeNull();
    expect(screen.getByRole("switch").hasAttribute("disabled")).toBe(true);
  });
});
