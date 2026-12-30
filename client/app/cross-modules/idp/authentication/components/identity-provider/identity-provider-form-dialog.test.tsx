import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
vi.mock(
  "@blocks-idp/iam/hooks/use-grant-scope",
  () => import("@/test-utils/__mocks__/grant-scope.mock"),
);

const h = vi.hoisted(() => ({
  useGetIdentityProviderById: vi.fn(),
  useGetIdentityProviders: vi.fn(),
  create: vi.fn(),
  update: vi.fn(),
  isCreating: false,
  isUpdating: false,
  showErrorToast: vi.fn(),
  showSuccessToast: vi.fn(),
}));

vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  useProjectStore: () => ({ selectedProject: { tenantId: "tenant-1" } }),
}));
vi.mock("@blocks-idp/settings/utils/auth-config-form", () => ({
  getBlocksIamBaseUrl: () => "https://iam.test",
}));
vi.mock("@/hooks/use-toast", () => ({
  showErrorToast: h.showErrorToast,
  showSuccessToast: h.showSuccessToast,
}));
vi.mock("@blocks-idp/authentication/hooks/use-identity-provider", () => ({
  useGetIdentityProviderById: (id: string, enabled: boolean) =>
    h.useGetIdentityProviderById(id, enabled),
  useGetIdentityProviders: () => h.useGetIdentityProviders(),
  useCreateIdentityProvider: () => ({ mutateAsync: h.create, isPending: h.isCreating }),
  useUpdateIdentityProvider: () => ({ mutateAsync: h.update, isPending: h.isUpdating }),
}));

// The SSO role/permission pickers pull in their own paginated queries; they are
// tested separately. Replace them with lightweight stubs so this suite stays
// focused on the dialog behaviour.
vi.mock("@blocks-idp/authentication/components/sso-initial-roles/sso-initial-roles", () => ({
  SSOInitialRoles: ({ roles }: { roles: unknown[] }) => (
    <div data-testid="sso-roles" data-count={roles.length} />
  ),
}));
vi.mock(
  "@blocks-idp/authentication/components/sso-initial-permissions/sso-initial-permissions",
  () => ({
    SSOInitialPermissions: ({ permissions }: { permissions: unknown[] }) => (
      <div data-testid="sso-permissions" data-count={permissions.length} />
    ),
  }),
);

import { IdentityProviderFormDialog } from "./identity-provider-form-dialog";

const loadingState = { data: undefined, isLoading: true, isError: false, error: null };
const idleState = { data: undefined, isLoading: false, isError: false, error: null };

const existingProvider = {
  itemId: "idp-1",
  providerType: "byos",
  provider: "acme-idp",
  displayName: "Acme",
  clientId: "client-abc",
  clientSecret: "",
  redirectUris: ["https://app.example.com/cb", "https://app.example.com/cb2"],
  initialRoles: ["admin"],
  initialPermissions: ["users:read"],
  requirePkce: true,
  isActive: true,
};

const successResponse = { isSuccess: true, data: existingProvider, errors: undefined };

describe("IdentityProviderFormDialog", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.isCreating = false;
    h.isUpdating = false;
    h.useGetIdentityProviderById.mockReturnValue(idleState);
    h.useGetIdentityProviders.mockReturnValue({ data: undefined });
    h.create.mockResolvedValue({ isSuccess: true });
    h.update.mockResolvedValue({ isSuccess: true });
  });

  it("does not render its content when closed", () => {
    render(<IdentityProviderFormDialog open={false} onOpenChange={vi.fn()} />);
    expect(screen.queryByText("Add Identity Provider")).toBeNull();
  });

  it("renders the create form with a social provider picker by default", () => {
    render(<IdentityProviderFormDialog open onOpenChange={vi.fn()} />);
    expect(screen.getByText("Add Identity Provider")).toBeTruthy();
    // Social is the default provider type, so a provider dropdown is shown.
    expect(screen.getByText("Select a provider")).toBeTruthy();
    expect(screen.getByPlaceholderText("Enter client ID")).toBeTruthy();
    expect(screen.getByPlaceholderText("Enter client secret")).toBeTruthy();
    expect(screen.getByRole("button", { name: "Add Provider" })).toBeTruthy();
  });

  it("toggles client id and client secret visibility", async () => {
    const user = userEvent.setup();
    render(<IdentityProviderFormDialog open onOpenChange={vi.fn()} />);
    const clientId = screen.getByPlaceholderText("Enter client ID") as HTMLInputElement;
    expect(clientId.type).toBe("password");
    // The eye toggle is the button adjacent to the client id input.
    const toggle = clientId.parentElement?.querySelector("button") as HTMLButtonElement;
    await user.click(toggle);
    expect(clientId.type).toBe("text");
    await user.click(toggle);
    expect(clientId.type).toBe("password");
  });

  it("adds and removes redirect URI rows", async () => {
    const user = userEvent.setup();
    render(<IdentityProviderFormDialog open onOpenChange={vi.fn()} />);
    const uriInputs = () => screen.getAllByPlaceholderText("https://your-app.com/callback");
    expect(uriInputs()).toHaveLength(1);
    await user.click(screen.getByRole("button", { name: /Add Redirect URI/i }));
    expect(uriInputs()).toHaveLength(2);
    // A remove button appears once there is more than one row.
    const removeButtons = screen
      .getAllByRole("button")
      .filter((b) => b.className.includes("hover:text-destructive"));
    await user.click(removeButtons[0]);
    expect(uriInputs()).toHaveLength(1);
  });

  it("shows the auto-generated well known url for the blocks-oidc provider type", async () => {
    const user = userEvent.setup();
    render(<IdentityProviderFormDialog open onOpenChange={vi.fn()} />);
    await user.click(screen.getByRole("combobox", { name: /Select Provider/i }));
    await user.click(await screen.findByRole("option", { name: "Blocks OIDC" }));
    const wellKnown = (await screen.findByLabelText("Well Known URL")) as HTMLInputElement;
    expect(wellKnown.readOnly).toBe(true);
    expect(wellKnown.value).toContain("tenant-1");
  });

  it("blocks submit and surfaces an error when every redirect uri is blank", async () => {
    const user = userEvent.setup();
    render(<IdentityProviderFormDialog open onOpenChange={vi.fn()} />);
    // Switch to BYOS so the provider name becomes a plain required text input.
    await user.click(screen.getByRole("combobox", { name: /Select Provider/i }));
    await user.click(await screen.findByRole("option", { name: "Bring your own SSO (BYOS)" }));

    await user.type(screen.getByPlaceholderText("my-identity-provider"), "acme-idp");
    await user.type(screen.getByPlaceholderText("Enter client ID"), "client-abc");
    await user.type(screen.getByPlaceholderText("Enter client secret"), "secret-xyz");

    const submit = await waitFor(() => {
      const btn = screen.getByRole("button", { name: "Add Provider" }) as HTMLButtonElement;
      expect(btn.disabled).toBe(false);
      return btn;
    });
    await user.click(submit);

    expect(await screen.findByText("At least one redirect URI is required")).toBeTruthy();
    expect(h.create).not.toHaveBeenCalled();
  });

  it("creates a provider and reports success", async () => {
    const user = userEvent.setup();
    const onOpenChange = vi.fn();
    render(<IdentityProviderFormDialog open onOpenChange={onOpenChange} />);

    await user.click(screen.getByRole("combobox", { name: /Select Provider/i }));
    await user.click(await screen.findByRole("option", { name: "Bring your own SSO (BYOS)" }));

    await user.type(screen.getByPlaceholderText("my-identity-provider"), "acme-idp");
    await user.type(screen.getByPlaceholderText("Enter client ID"), "client-abc");
    await user.type(screen.getByPlaceholderText("Enter client secret"), "secret-xyz");
    await user.type(
      screen.getByPlaceholderText("https://your-app.com/callback"),
      "https://app.example.com/cb",
    );

    const submit = await waitFor(() => {
      const btn = screen.getByRole("button", { name: "Add Provider" }) as HTMLButtonElement;
      expect(btn.disabled).toBe(false);
      return btn;
    });
    await user.click(submit);

    await waitFor(() => expect(h.create).toHaveBeenCalledTimes(1));
    const payload = h.create.mock.calls[0][0];
    expect(payload.provider).toBe("acme-idp");
    expect(payload.redirectUris).toContain("https://app.example.com/cb");
    expect(h.showSuccessToast).toHaveBeenCalled();
    await waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false));
  });

  it("surfaces the server errors when create is not successful", async () => {
    h.create.mockResolvedValue({ isSuccess: false, errors: { provider: "duplicate" } });
    const user = userEvent.setup();
    render(<IdentityProviderFormDialog open onOpenChange={vi.fn()} />);

    await user.click(screen.getByRole("combobox", { name: /Select Provider/i }));
    await user.click(await screen.findByRole("option", { name: "Bring your own SSO (BYOS)" }));
    await user.type(screen.getByPlaceholderText("my-identity-provider"), "acme-idp");
    await user.type(screen.getByPlaceholderText("Enter client ID"), "client-abc");
    await user.type(screen.getByPlaceholderText("Enter client secret"), "secret-xyz");
    await user.type(
      screen.getByPlaceholderText("https://your-app.com/callback"),
      "https://app.example.com/cb",
    );

    const submit = await waitFor(() => {
      const btn = screen.getByRole("button", { name: "Add Provider" }) as HTMLButtonElement;
      expect(btn.disabled).toBe(false);
      return btn;
    });
    await user.click(submit);

    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith({ errors: { provider: "duplicate" } }),
    );
    expect(h.showSuccessToast).not.toHaveBeenCalled();
  });

  it("shows a loading skeleton while an existing provider is being fetched", () => {
    h.useGetIdentityProviderById.mockReturnValue(loadingState);
    render(<IdentityProviderFormDialog open onOpenChange={vi.fn()} editId="idp-1" />);
    expect(screen.getByText("Edit Identity Provider")).toBeTruthy();
    expect(screen.getByLabelText("Loading provider")).toBeTruthy();
  });

  it("populates the form and updates an existing provider", async () => {
    h.useGetIdentityProviderById.mockReturnValue({ ...idleState, data: successResponse });
    const user = userEvent.setup();
    const onOpenChange = vi.fn();
    render(<IdentityProviderFormDialog open onOpenChange={onOpenChange} editId="idp-1" />);

    // Existing redirect uris are hydrated into the form.
    await waitFor(() =>
      expect(screen.getAllByDisplayValue(/^https?:\/\/app\.example\.com(?:\/.*)?$/)).toHaveLength(
        2,
      ),
    );
    const clientId = screen.getByPlaceholderText("Enter client ID") as HTMLInputElement;
    expect(clientId.value).toBe("client-abc");
    expect(clientId.disabled).toBe(true);

    const submit = await waitFor(() => {
      const btn = screen.getByRole("button", { name: "Save Changes" }) as HTMLButtonElement;
      expect(btn.disabled).toBe(false);
      return btn;
    });
    await user.click(submit);

    await waitFor(() => expect(h.update).toHaveBeenCalledTimes(1));
    expect(h.update.mock.calls[0][0].id).toBe("idp-1");
    expect(h.showSuccessToast).toHaveBeenCalled();
  });

  it("closes the dialog and reports an error when the provider cannot be loaded", async () => {
    h.useGetIdentityProviderById.mockReturnValue({
      ...idleState,
      data: { isSuccess: false, errors: { not_found: "gone" } },
    });
    const onOpenChange = vi.fn();
    render(<IdentityProviderFormDialog open onOpenChange={onOpenChange} editId="idp-1" />);
    await waitFor(() => expect(h.showErrorToast).toHaveBeenCalled());
    expect(onOpenChange).toHaveBeenCalledWith(false);
  });

  it("closes the dialog when the fetch itself errors", async () => {
    h.useGetIdentityProviderById.mockReturnValue({
      data: undefined,
      isLoading: false,
      isError: true,
      error: { errors: { server: "boom" } },
    });
    const onOpenChange = vi.fn();
    render(<IdentityProviderFormDialog open onOpenChange={onOpenChange} editId="idp-1" />);
    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith({ errors: { server: "boom" } }),
    );
    expect(onOpenChange).toHaveBeenCalledWith(false);
  });

  it("cancel triggers onOpenChange(false)", async () => {
    const user = userEvent.setup();
    const onOpenChange = vi.fn();
    render(<IdentityProviderFormDialog open onOpenChange={onOpenChange} />);
    await user.click(screen.getByRole("button", { name: "Cancel" }));
    expect(onOpenChange).toHaveBeenCalledWith(false);
  });

  it("renders a disabled saving button while a mutation is pending", () => {
    h.isCreating = true;
    render(<IdentityProviderFormDialog open onOpenChange={vi.fn()} />);
    const saving = screen.getByRole("button", { name: /Saving/ }) as HTMLButtonElement;
    expect(saving.disabled).toBe(true);
  });

  it("preselects Select Provider and Provider Name from presetProviderType/presetProvider", () => {
    render(
      <IdentityProviderFormDialog
        open
        onOpenChange={vi.fn()}
        presetProviderType="social"
        presetProvider="google"
      />,
    );
    expect(screen.getAllByText("Google").length).toBeGreaterThan(0);
  });

  it("shows the IAM login redirect URI for a social provider and adds it to the list", async () => {
    const user = userEvent.setup();
    render(
      <IdentityProviderFormDialog
        open
        onOpenChange={vi.fn()}
        presetProviderType="social"
        presetProvider="google"
      />,
    );
    const expected = "https://iam.test/oidc/google/callback/tenant-1";
    const panel = screen.getByTestId("login-redirect-uri");
    const shown = screen.getByLabelText("Redirect URI for the IAM login page") as HTMLInputElement;
    expect(shown.value).toBe(expected);
    expect(panel.textContent).toContain("Not in the list yet.");

    await user.click(screen.getByRole("button", { name: "Add to list" }));

    const rows = screen.getAllByPlaceholderText(
      "https://your-app.com/callback",
    ) as HTMLInputElement[];
    expect(rows).toHaveLength(1);
    expect(rows[0].value).toBe(expected);
    expect(panel.textContent).not.toContain("Not in the list yet.");
  });

  it("does not show the IAM login redirect URI for a non-social provider type", () => {
    render(
      <IdentityProviderFormDialog open onOpenChange={vi.fn()} presetProviderType="blocks-oidc" />,
    );
    expect(screen.queryByTestId("login-redirect-uri")).toBeNull();
  });

  it("preselects Blocks OIDC via presetProviderType and reveals its Well Known URL", () => {
    render(
      <IdentityProviderFormDialog open onOpenChange={vi.fn()} presetProviderType="blocks-oidc" />,
    );
    expect(screen.getByLabelText("Well Known URL")).toBeTruthy();
  });

  it("C5: keeps both social providers selectable - each can hold several entries", async () => {
    const user = userEvent.setup();
    render(<IdentityProviderFormDialog open onOpenChange={vi.fn()} />);
    const providerNameSelect = screen.getByRole("combobox", { name: /Provider Name/i });
    await user.click(providerNameSelect);
    expect(await screen.findByRole("option", { name: /Google/i })).toBeTruthy();
    expect(await screen.findByRole("option", { name: /Microsoft/i })).toBeTruthy();
  });

  it("C6: keeps Social in the Select Provider list alongside the enterprise types", async () => {
    const user = userEvent.setup();
    render(<IdentityProviderFormDialog open onOpenChange={vi.fn()} />);
    const providerTypeSelect = screen.getByRole("combobox", { name: /Select Provider/i });
    await user.click(providerTypeSelect);
    expect(await screen.findByRole("option", { name: "Social" })).toBeTruthy();
    expect(await screen.findByRole("option", { name: "Blocks OIDC" })).toBeTruthy();
  });

  it("H1/H2: shows the pre-fill banner and help box for a gallery-picked social provider", () => {
    render(
      <IdentityProviderFormDialog
        open
        onOpenChange={vi.fn()}
        presetProviderType="social"
        presetProvider="google"
      />,
    );
    expect(screen.getByRole("button", { name: "Change" })).toBeTruthy();
    expect(
      screen.getByText("Allow your users to seamlessly log in with their trusted Google Account."),
    ).toBeTruthy();
    expect(screen.getByText("Where do I find these?")).toBeTruthy();
    expect(screen.getByText(/Google Cloud Console/)).toBeTruthy();
  });

  it("H1/H2: shows the pre-fill banner and help box for a gallery-picked Blocks OIDC", () => {
    render(
      <IdentityProviderFormDialog open onOpenChange={vi.fn()} presetProviderType="blocks-oidc" />,
    );
    expect(screen.getByRole("button", { name: "Change" })).toBeTruthy();
    expect(
      screen.getByText(
        "Federate against another Blocks project. The discovery URL is filled in for you.",
      ),
    ).toBeTruthy();
    expect(screen.getByText(/OIDC issuer/)).toBeTruthy();
  });

  it("H3: shows the help box (but not the banner) for a manual pick with no gallery preset", async () => {
    const user = userEvent.setup();
    render(<IdentityProviderFormDialog open onOpenChange={vi.fn()} />);
    expect(screen.queryByRole("button", { name: "Change" })).toBeNull();

    await user.click(screen.getByRole("combobox", { name: /Select Provider/i }));
    await user.click(await screen.findByRole("option", { name: "Blocks OIDC" }));

    expect(await screen.findByText(/OIDC issuer/)).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Change" })).toBeNull();
  });

  it("H4/C5: Change clears the banner/help box and resets to the blank-dialog state", async () => {
    const user = userEvent.setup();
    render(
      <IdentityProviderFormDialog
        open
        onOpenChange={vi.fn()}
        presetProviderType="social"
        presetProvider="google"
      />,
    );
    await user.click(screen.getByRole("button", { name: "Change" }));

    expect(screen.queryByRole("button", { name: "Change" })).toBeNull();
    expect(screen.queryByText("Where do I find these?")).toBeNull();
    const submit = screen.getByRole("button", { name: "Add Provider" }) as HTMLButtonElement;
    expect(submit.disabled).toBe(true);
  });

  it("C2: manually re-picking the same provider after Change shows help but not the banner", async () => {
    const user = userEvent.setup();
    render(
      <IdentityProviderFormDialog
        open
        onOpenChange={vi.fn()}
        presetProviderType="social"
        presetProvider="google"
      />,
    );
    await user.click(screen.getByRole("button", { name: "Change" }));

    await user.click(screen.getByRole("combobox", { name: /Provider Name/i }));
    await user.click(await screen.findByRole("option", { name: /Google/i }));

    expect(await screen.findByText(/Google Cloud Console/)).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Change" })).toBeNull();
  });

  it("H5/C4: edit mode never shows the banner, Change button, or help box, even with presets set", async () => {
    h.useGetIdentityProviderById.mockReturnValue({ ...idleState, data: successResponse });
    render(
      <IdentityProviderFormDialog
        open
        onOpenChange={vi.fn()}
        editId="idp-1"
        presetProviderType="social"
        presetProvider="google"
      />,
    );
    await waitFor(() => expect(screen.getByText("Edit Identity Provider")).toBeTruthy());
    expect(screen.queryByRole("button", { name: "Change" })).toBeNull();
    expect(screen.queryByText("Where do I find these?")).toBeNull();
  });

  it("C1: reopening the dialog shows the banner again, even if it was dismissed before", async () => {
    const user = userEvent.setup();
    const { rerender } = render(
      <IdentityProviderFormDialog open onOpenChange={vi.fn()} presetProviderType="byos" />,
    );
    expect(screen.getByText("Bring your own SSO")).toBeTruthy();
    await user.click(screen.getByRole("button", { name: "Change" }));
    expect(screen.queryByRole("button", { name: "Change" })).toBeNull();

    rerender(
      <IdentityProviderFormDialog open={false} onOpenChange={vi.fn()} presetProviderType="byos" />,
    );
    rerender(<IdentityProviderFormDialog open onOpenChange={vi.fn()} presetProviderType="byos" />);

    expect(await screen.findByRole("button", { name: "Change" })).toBeTruthy();
  });

  describe("several Google or Microsoft entries", () => {
    const TENANT_URL =
      "https://login.microsoftonline.com/contoso.onmicrosoft.com/v2.0/.well-known/openid-configuration";
    const COMMON_URL =
      "https://login.microsoftonline.com/common/v2.0/.well-known/openid-configuration";

    const socialEntry = (itemId: string, provider: string, displayName: string) => ({
      itemId,
      provider,
      providerType: "social",
      displayName,
      clientId: `${itemId}-client`,
      isActive: true,
    });
    const mockEntries = (entries: unknown[]) =>
      h.useGetIdentityProviders.mockReturnValue({ data: { isSuccess: true, data: entries } });
    const displayName = () => screen.getByLabelText(/Display Name/) as HTMLInputElement;
    const addButton = () =>
      screen.getByRole("button", { name: "Add Provider" }) as HTMLButtonElement;
    const fillCredentials = async (user: ReturnType<typeof userEvent.setup>) => {
      await user.type(screen.getByPlaceholderText("Enter client ID"), "client-abc");
      await user.type(screen.getByPlaceholderText("Enter client secret"), "secret-xyz");
      await user.type(
        screen.getByPlaceholderText("https://your-app.com/callback"),
        "https://app.example.com/cb",
      );
    };
    const openPreset = (provider: "google" | "microsoft") =>
      render(
        <IdentityProviderFormDialog
          open
          onOpenChange={vi.fn()}
          presetProviderType="social"
          presetProvider={provider}
        />,
      );

    it("names a new Google entry after Google and sends that name", async () => {
      const user = userEvent.setup();
      openPreset("google");
      await waitFor(() => expect(displayName().value).toBe("Google"));
      await fillCredentials(user);
      await waitFor(() => expect(addButton().disabled).toBe(false));
      await user.click(addButton());

      await waitFor(() => expect(h.create).toHaveBeenCalledTimes(1));
      expect(h.create.mock.calls[0][0].displayName).toBe("Google");
      expect(h.create.mock.calls[0][0].provider).toBe("google");
      expect(screen.queryByLabelText("Microsoft Tenant")).toBeNull();
    });

    it("asks for a name of its own when another Google entry already has the provider's", async () => {
      mockEntries([socialEntry("g1", "google", "Google")]);
      const user = userEvent.setup();
      openPreset("google");
      await fillCredentials(user);
      expect(displayName().value).toBe("");
      await waitFor(() => expect(addButton().disabled).toBe(true));

      await user.type(displayName(), "google ");
      expect(await screen.findByText("Another Google entry already uses this name.")).toBeTruthy();
      expect(addButton().disabled).toBe(true);

      await user.clear(displayName());
      await user.type(displayName(), "Customer accounts");
      await waitFor(() => expect(addButton().disabled).toBe(false));
      await user.click(addButton());
      await waitFor(() => expect(h.create).toHaveBeenCalledTimes(1));
      expect(h.create.mock.calls[0][0].displayName).toBe("Customer accounts");
    });

    it("sends a Microsoft tenant as that tenant's discovery URL", async () => {
      const user = userEvent.setup();
      openPreset("microsoft");
      await user.type(screen.getByLabelText("Microsoft Tenant"), "contoso.onmicrosoft.com");
      await fillCredentials(user);
      await waitFor(() => expect(addButton().disabled).toBe(false));
      await user.click(addButton());

      await waitFor(() => expect(h.create).toHaveBeenCalledTimes(1));
      expect(h.create.mock.calls[0][0].wellKnownUrl).toBe(TENANT_URL);
      expect(h.create.mock.calls[0][0].displayName).toBe("Microsoft");
    });

    it("leaves a new Microsoft entry without a tenant on the common endpoint", async () => {
      const user = userEvent.setup();
      openPreset("microsoft");
      await fillCredentials(user);
      await waitFor(() => expect(addButton().disabled).toBe(false));
      await user.click(addButton());

      await waitFor(() => expect(h.create).toHaveBeenCalledTimes(1));
      expect(h.create.mock.calls[0][0].wellKnownUrl).toBe("");
    });

    it("refuses a tenant with characters a directory id or domain cannot have", async () => {
      const user = userEvent.setup();
      openPreset("microsoft");
      await user.type(screen.getByLabelText("Microsoft Tenant"), "contoso/evil");
      expect(
        await screen.findByText(
          "Use a directory ID or a domain: letters, digits, dots and hyphens only.",
        ),
      ).toBeTruthy();
    });

    it("loads a Microsoft entry's tenant, and clearing it moves the entry back to common", async () => {
      h.useGetIdentityProviderById.mockReturnValue({
        ...idleState,
        data: {
          isSuccess: true,
          data: {
            ...existingProvider,
            itemId: "idp-ms",
            providerType: "social",
            provider: "microsoft",
            displayName: "Contoso staff",
            wellKnownUrl: TENANT_URL,
          },
        },
      });
      const user = userEvent.setup();
      render(<IdentityProviderFormDialog open onOpenChange={vi.fn()} editId="idp-ms" />);

      const tenant = (await screen.findByLabelText("Microsoft Tenant")) as HTMLInputElement;
      await waitFor(() => expect(tenant.value).toBe("contoso.onmicrosoft.com"));
      await user.clear(tenant);
      const save = screen.getByRole("button", { name: "Save Changes" }) as HTMLButtonElement;
      await waitFor(() => expect(save.disabled).toBe(false));
      await user.click(save);

      await waitFor(() => expect(h.update).toHaveBeenCalledTimes(1));
      expect(h.update.mock.calls[0][0].provider.wellKnownUrl).toBe(COMMON_URL);
      expect(h.update.mock.calls[0][0].provider.displayName).toBe("Contoso staff");
    });
  });

  // #414 §6.1 (story #409 rules 3-4): email domains on social entries.
  describe("Domains (#414)", () => {
    const domainsInput = () => screen.getByLabelText("Domains") as HTMLInputElement;
    const addButton = () =>
      screen.getByRole("button", { name: "Add Provider" }) as HTMLButtonElement;
    const saveButton = () =>
      screen.getByRole("button", { name: "Save Changes" }) as HTMLButtonElement;
    const chipTexts = () =>
      screen
        .queryAllByRole("button", { name: /^Remove / })
        .map((button) => button.getAttribute("aria-label")?.replace(/^Remove /, ""));
    const openMicrosoftAdd = () =>
      render(
        <IdentityProviderFormDialog
          open
          onOpenChange={vi.fn()}
          presetProviderType="social"
          presetProvider="microsoft"
        />,
      );
    const fillCredentials = async (user: ReturnType<typeof userEvent.setup>) => {
      await user.type(screen.getByPlaceholderText("Enter client ID"), "client-abc");
      await user.type(screen.getByPlaceholderText("Enter client secret"), "secret-xyz");
      await user.type(
        screen.getByPlaceholderText("https://your-app.com/callback"),
        "https://app.example.com/cb",
      );
    };
    const socialRead = (domains: unknown) => ({
      ...existingProvider,
      itemId: "idp-ms",
      providerType: "social",
      provider: "microsoft",
      displayName: "Contoso staff",
      domains,
    });
    const openEdit = (domains: unknown) => {
      h.useGetIdentityProviderById.mockReturnValue({
        ...idleState,
        data: { isSuccess: true, data: socialRead(domains) },
      });
      return render(<IdentityProviderFormDialog open onOpenChange={vi.fn()} editId="idp-ms" />);
    };

    it("H1: shows Domains with its hint after Microsoft Tenant and before Client ID", () => {
      openMicrosoftAdd();
      const field = domainsInput();
      expect(field.id).toBe("domains");
      expect(field.placeholder).toBe("Type and press enter");
      expect(
        screen.getByText(
          "People whose email is at one of these domains are sent to this provider. Exact domains only: example.com does not cover mail.example.com. Up to 50.",
        ),
      ).toBeTruthy();
      const tenant = screen.getByLabelText("Microsoft Tenant");
      const clientId = screen.getByPlaceholderText("Enter client ID");
      expect(tenant.compareDocumentPosition(field) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
      expect(
        field.compareDocumentPosition(clientId) & Node.DOCUMENT_POSITION_FOLLOWING,
      ).toBeTruthy();
    });

    it("H2, H3: adds normalised chips and sends them in order on create", async () => {
      const user = userEvent.setup();
      openMicrosoftAdd();
      await user.type(domainsInput(), "  SeliseGroup.COM {Enter}");
      expect(domainsInput().value).toBe("");
      await user.type(domainsInput(), "müller.de{Enter}");
      await user.type(domainsInput(), "example.com.{Enter}");
      expect(chipTexts()).toEqual(["selisegroup.com", "xn--mller-kva.de", "example.com"]);

      await fillCredentials(user);
      await waitFor(() => expect(addButton().disabled).toBe(false));
      await user.click(addButton());
      await waitFor(() => expect(h.create).toHaveBeenCalledTimes(1));
      expect(h.create.mock.calls[0][0].domains).toEqual([
        "selisegroup.com",
        "xn--mller-kva.de",
        "example.com",
      ]);
    });

    it("H3, C8: a new social entry without chips sends domains: []", async () => {
      const user = userEvent.setup();
      openMicrosoftAdd();
      await fillCredentials(user);
      await waitFor(() => expect(addButton().disabled).toBe(false));
      await user.click(addButton());
      await waitFor(() => expect(h.create).toHaveBeenCalledTimes(1));
      expect(h.create.mock.calls[0][0].domains).toEqual([]);
    });

    it("C1: an invalid domain shows the message, marks the field invalid and adds no chip", async () => {
      const user = userEvent.setup();
      openMicrosoftAdd();
      await user.type(domainsInput(), "@x.com");
      const message = screen.getByText(
        "Enter a domain such as example.com, without @, http://, a path, a port or *.",
      );
      expect(domainsInput().getAttribute("aria-invalid")).toBe("true");
      expect(domainsInput().getAttribute("aria-describedby")).toBe(message.id);
      await user.keyboard("{Enter}");
      expect(chipTexts()).toEqual([]);
      expect(h.create).not.toHaveBeenCalled();
    });

    it("C2: a normalised duplicate is refused with its message", async () => {
      const user = userEvent.setup();
      openMicrosoftAdd();
      await user.type(domainsInput(), "a.com{Enter}");
      await user.type(domainsInput(), "A.com{Enter}");
      expect(screen.getByText("a.com is already in the list.")).toBeTruthy();
      expect(chipTexts()).toEqual(["a.com"]);
    });

    it("C3: with 50 chips another domain is refused and never sent", async () => {
      const fifty = Array.from({ length: 50 }, (_, i) => `d${i}.example.com`);
      const user = userEvent.setup();
      openEdit(fifty);
      await waitFor(() => expect(chipTexts()).toHaveLength(50));
      await user.type(domainsInput(), "new.example.com{Enter}");
      expect(screen.getByText("A provider can have up to 50 domains.")).toBeTruthy();
      expect(chipTexts()).toHaveLength(50);
      await user.clear(domainsInput());
      await waitFor(() => expect(saveButton().disabled).toBe(false));
      await user.click(saveButton());
      await waitFor(() => expect(h.update).toHaveBeenCalledTimes(1));
      expect(h.update.mock.calls[0][0].provider.domains).toEqual(fifty);
    });

    it("H5, H4: edit shows the read domains in order; removing one and all sends the full list", async () => {
      const user = userEvent.setup();
      openEdit(["a.com", "b.com"]);
      await waitFor(() => expect(chipTexts()).toEqual(["a.com", "b.com"]));
      await user.click(screen.getByRole("button", { name: "Remove a.com" }));
      await waitFor(() => expect(saveButton().disabled).toBe(false));
      await user.click(saveButton());
      await waitFor(() => expect(h.update).toHaveBeenCalledTimes(1));
      expect(h.update.mock.calls[0][0].provider.domains).toEqual(["b.com"]);

      await user.click(screen.getByRole("button", { name: "Remove b.com" }));
      await user.click(saveButton());
      await waitFor(() => expect(h.update).toHaveBeenCalledTimes(2));
      expect(h.update.mock.calls[1][0].provider.domains).toEqual([]);
    });

    it.each([
      ["absent", undefined],
      ["null", null],
    ])("C8: a read with domains %s shows no chips and saves []", async (_label, domains) => {
      const user = userEvent.setup();
      openEdit(domains);
      await waitFor(() => expect(saveButton().disabled).toBe(false));
      expect(chipTexts()).toEqual([]);
      await user.click(saveButton());
      await waitFor(() => expect(h.update).toHaveBeenCalledTimes(1));
      expect(h.update.mock.calls[0][0].provider.domains).toEqual([]);
    });

    it("C7: text not added with Enter blocks Save with a reminder and sends nothing", async () => {
      const user = userEvent.setup();
      openEdit(["a.com"]);
      await waitFor(() => expect(chipTexts()).toEqual(["a.com"]));
      await user.type(domainsInput(), "x.com");
      await waitFor(() => expect(saveButton().disabled).toBe(false));
      await user.click(saveButton());
      expect((await screen.findByRole("alert")).textContent).toBe(
        "Press Enter to add x.com, or clear the field.",
      );
      expect(h.update).not.toHaveBeenCalled();

      await user.clear(domainsInput());
      expect(screen.queryByText("Press Enter to add x.com, or clear the field.")).toBeNull();
      await user.click(saveButton());
      await waitFor(() => expect(h.update).toHaveBeenCalledTimes(1));
    });

    it("C4: BYOS has no Domains field and its update sends no domains key", async () => {
      h.useGetIdentityProviderById.mockReturnValue({
        ...idleState,
        data: { isSuccess: true, data: { ...existingProvider, domains: [] } },
      });
      const user = userEvent.setup();
      render(<IdentityProviderFormDialog open onOpenChange={vi.fn()} editId="idp-1" />);
      await waitFor(() => expect(saveButton().disabled).toBe(false));
      expect(screen.queryByLabelText("Domains")).toBeNull();
      await user.click(saveButton());
      await waitFor(() => expect(h.update).toHaveBeenCalledTimes(1));
      expect("domains" in h.update.mock.calls[0][0].provider).toBe(false);
    });

    it("C4: switching a new entry to BYOS after adding chips hides the field and sends no domains", async () => {
      const user = userEvent.setup();
      render(<IdentityProviderFormDialog open onOpenChange={vi.fn()} />);
      await user.type(domainsInput(), "a.com{Enter}");
      expect(chipTexts()).toEqual(["a.com"]);
      await user.click(screen.getByRole("combobox", { name: /Select Provider/i }));
      await user.click(await screen.findByRole("option", { name: "Bring your own SSO (BYOS)" }));
      expect(screen.queryByLabelText("Domains")).toBeNull();
      await user.type(screen.getByPlaceholderText("my-identity-provider"), "acme");
      await fillCredentials(user);
      await waitFor(() => expect(addButton().disabled).toBe(false));
      await user.click(addButton());
      await waitFor(() => expect(h.create).toHaveBeenCalledTimes(1));
      expect("domains" in h.create.mock.calls[0][0]).toBe(false);
    });

    const domainErrorBody = {
      "Domains[1]": "is not a valid domain",
      Domains: "A provider can have up to 50 domains.",
      DisplayName: "x",
    };

    it.each([
      ["a thrown 400", () => h.update.mockRejectedValue({ errors: domainErrorBody })],
      [
        "isSuccess: false",
        () => h.update.mockResolvedValue({ isSuccess: false, errors: domainErrorBody }),
      ],
    ])(
      "C5: %s shows domain errors under the field and toasts only the rest",
      async (_l, arrange) => {
        arrange();
        const onOpenChange = vi.fn();
        h.useGetIdentityProviderById.mockReturnValue({
          ...idleState,
          data: { isSuccess: true, data: socialRead(["a.com", "b.com"]) },
        });
        const user = userEvent.setup();
        render(<IdentityProviderFormDialog open onOpenChange={onOpenChange} editId="idp-ms" />);
        await waitFor(() => expect(chipTexts()).toEqual(["a.com", "b.com"]));
        await user.click(saveButton());

        await waitFor(() =>
          expect(screen.getAllByRole("alert").map((n) => n.textContent)).toEqual([
            "b.com: is not a valid domain",
            "A provider can have up to 50 domains.",
          ]),
        );
        expect(h.showErrorToast).toHaveBeenCalledTimes(1);
        expect(h.showErrorToast).toHaveBeenCalledWith({ errors: { DisplayName: "x" } });
        expect(onOpenChange).not.toHaveBeenCalledWith(false);
        expect(chipTexts()).toEqual(["a.com", "b.com"]);

        // Changing the chips clears IAM's messages.
        await user.click(screen.getByRole("button", { name: "Remove a.com" }));
        expect(screen.queryAllByRole("alert")).toHaveLength(0);
      },
    );

    it("C5: only domain keys means no toast", async () => {
      h.update.mockRejectedValue({ errors: { "Domains[0]": "is not a valid domain" } });
      const user = userEvent.setup();
      openEdit(["a.com"]);
      await waitFor(() => expect(chipTexts()).toEqual(["a.com"]));
      await user.click(saveButton());
      expect(await screen.findByText("a.com: is not a valid domain")).toBeTruthy();
      expect(h.showErrorToast).not.toHaveBeenCalled();
    });

    it("C6: other save errors keep today's toast and the dialog open", async () => {
      h.update.mockRejectedValue({ errors: { DisplayName: "x" } });
      const onOpenChange = vi.fn();
      h.useGetIdentityProviderById.mockReturnValue({
        ...idleState,
        data: { isSuccess: true, data: socialRead(["a.com"]) },
      });
      const user = userEvent.setup();
      render(<IdentityProviderFormDialog open onOpenChange={onOpenChange} editId="idp-ms" />);
      await waitFor(() => expect(chipTexts()).toEqual(["a.com"]));
      await user.click(saveButton());
      await waitFor(() =>
        expect(h.showErrorToast).toHaveBeenCalledWith({ errors: { DisplayName: "x" } }),
      );
      expect(screen.queryAllByRole("alert")).toHaveLength(0);
      expect(onOpenChange).not.toHaveBeenCalledWith(false);
    });

    it("C6: after a failed create, the refreshed list blocks a second entry with the same name", async () => {
      h.create.mockRejectedValue({ errors: { "Domains[0]": "could not be saved" } });
      const user = userEvent.setup();
      const onOpenChange = vi.fn();
      const dialog = () => (
        <IdentityProviderFormDialog
          open
          onOpenChange={onOpenChange}
          presetProviderType="social"
          presetProvider="microsoft"
        />
      );
      const view = render(dialog());
      await user.clear(screen.getByLabelText(/Display Name/));
      await user.type(screen.getByLabelText(/Display Name/), "Contoso staff");
      await user.type(domainsInput(), "a.com{Enter}");
      await fillCredentials(user);
      await waitFor(() => expect(addButton().disabled).toBe(false));
      await user.click(addButton());
      expect(await screen.findByText("a.com: could not be saved")).toBeTruthy();

      // IAM saved the provider before failing on its domains: the invalidated list now has it.
      h.useGetIdentityProviders.mockReturnValue({
        data: { isSuccess: true, data: [{ ...socialRead(["a.com"]), domains: [] }] },
      });
      view.rerender(dialog());
      expect(
        await screen.findByText("Another Microsoft entry already uses this name."),
      ).toBeTruthy();
      await waitFor(() => expect(addButton().disabled).toBe(true));
      expect(chipTexts()).toEqual(["a.com"]);
      expect(onOpenChange).not.toHaveBeenCalledWith(false);
    });

    it("P1: opening the dialog never calls the lookup or the social start", () => {
      openMicrosoftAdd();
      expect(h.create).not.toHaveBeenCalled();
      expect(h.update).not.toHaveBeenCalled();
    });
  });
});
