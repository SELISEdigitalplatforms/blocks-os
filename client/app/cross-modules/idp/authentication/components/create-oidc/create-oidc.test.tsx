import { readFileSync } from "node:fs";
import { resolve } from "node:path";
import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({
  saveOidc: vi.fn(),
  isPending: false,
  useGetAuthOidcCredential: vi.fn(),
  useGetAuthConfig: vi.fn(),
  useGetTenantLoginPolicy: vi.fn(),
  useGetIdentityProviders: vi.fn(),
  showErrorToast: vi.fn(),
  showSuccessToast: vi.fn(),
}));

vi.mock("@seliseblocks/genesis-os", async (importOriginal) => {
  const Passthrough = ({ children }: { children?: React.ReactNode }) => <>{children}</>;
  return {
    ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
    useProjectStore: () => ({ selectedProject: { tenantId: "tenant-1" } }),
    Tooltip: Passthrough,
    TooltipTrigger: Passthrough,
    TooltipContent: Passthrough,
    TooltipProvider: Passthrough,
  };
});
vi.mock("@blocks-idp/authentication/hooks/use-auth-oidc", () => ({
  useSaveAuthOidc: () => ({ mutateAsync: h.saveOidc, isPending: h.isPending }),
  useGetAuthOidcCredential: (args: unknown, enabled: boolean) =>
    h.useGetAuthOidcCredential(args, enabled),
}));
vi.mock("@blocks-idp/authentication/hooks/use-auth-config", () => ({
  useGetAuthConfig: (args: unknown, enabled: boolean) => h.useGetAuthConfig(args, enabled),
}));
vi.mock("@blocks-idp/authentication/hooks/use-login-policy", () => ({
  useGetTenantLoginPolicy: () => h.useGetTenantLoginPolicy(),
}));
vi.mock("@blocks-idp/authentication/hooks/use-identity-provider", () => ({
  useGetIdentityProviders: () => h.useGetIdentityProviders(),
}));
vi.mock("@/hooks/use-toast", () => ({
  showErrorToast: h.showErrorToast,
  showSuccessToast: h.showSuccessToast,
}));
vi.mock("@seliseblocks/genesis-os/hooks", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os/hooks")>()),
  useScopedPath: () => (path: string) => `/app/${path}`,
}));

import { MemoryRouter, Route, Routes } from "react-router";
import { CreateOIDC } from "./create-oidc";
import { OidcClientEditor } from "../oidc-client-page/oidc-client-page";

const WEB_HELPER = "For browser-based apps.";
const MOBILE_HELPER =
  "For iOS and Android apps. Uses a public client with PKCE, and the app receives tokens in the token response.";
const WEB_APP_SCHEME_MESSAGE = "Mobile app redirect URIs need the Mobile app application type.";
const MOBILE_INVALID_MESSAGE =
  "Enter an HTTPS URL or a mobile app URI such as com.example.app://callback.";
const HTTPS_MESSAGE =
  "Enter a valid HTTPS URL with a public domain (e.g. https://example.com/callback). Localhost may use HTTP.";
const WEB_PLACEHOLDER = "https://example.com/oidc";
const MOBILE_PLACEHOLDER = "com.example.app://callback";

type User = ReturnType<typeof userEvent.setup>;

const mockCredential = (overrides: Record<string, unknown> = {}) =>
  h.useGetAuthOidcCredential.mockReturnValue({
    data: {
      oIDCClientCredential: {
        clientDisplayName: "Existing",
        redirectUris: ["https://existing.example.com/cb"],
        scope: "openid",
        isActive: true,
        requirePkce: true,
        isAutoRedirect: false,
        isDeviceFlowClient: false,
        registerAsIdentityProvider: true,
        allowedResponseTypes: ["code"],
        ...overrides,
      },
    },
    isLoading: false,
  });

const openCreate = async (user: User) => {
  render(<CreateOIDC />);
  await user.click(screen.getByRole("button", { name: /Create/i }));
  await screen.findByRole("heading", { name: "New OIDC Client" });
};

/** An existing client is edited on its own page; a successful save goes back to the list. */
const renderEditPage = () =>
  render(
    <MemoryRouter initialEntries={["/app/secret-management/oidc/clients/oidc-1"]}>
      <Routes>
        <Route
          path="/app/secret-management/oidc/clients/:clientId"
          element={<OidcClientEditor clientId="oidc-1" />}
        />
        <Route path="/app/secret-management/oidc" element={<p>OIDC client list</p>} />
      </Routes>
    </MemoryRouter>,
  );

const openEdit = async (_user?: User) => {
  renderEditPage();
  await waitFor(() => expect(screen.getByDisplayValue("Existing")).toBeTruthy());
};

const radio = (name: "Web application" | "Mobile app") => screen.getByRole("radio", { name });
const isChecked = (el: HTMLElement) => el.getAttribute("aria-checked") === "true";
const uriInput = (idx = 0) =>
  screen
    .getAllByRole("textbox")
    .filter((el) => el.getAttribute("name") === `redirectUris.${idx}.value`)[0] as HTMLInputElement;
const submitButton = (name: "Add" | "Update" = "Add") =>
  screen.getByRole("button", { name }) as HTMLButtonElement;
const lastPayload = () => h.saveOidc.mock.calls[0][0];
const SECRET_DIALOG = { name: "Copy your client secret now" };
const UPDATED = "OIDC Client updated successfully";
const UPDATED_ROTATE = `${UPDATED}. Use Rotate secret to get the client secret.`;

describe("CreateOIDC", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.isPending = false;
    h.saveOidc.mockResolvedValue({ isSuccess: true });
    h.useGetAuthOidcCredential.mockReturnValue({ data: undefined, isLoading: false });
    h.useGetAuthConfig.mockReturnValue({ data: undefined });
    h.useGetTenantLoginPolicy.mockReturnValue({ data: undefined });
    h.useGetIdentityProviders.mockReturnValue({ data: undefined });
  });

  it("opens the create dialog from the Create trigger", async () => {
    const user = userEvent.setup();
    render(<CreateOIDC />);
    await user.click(screen.getByRole("button", { name: /Create/i }));
    expect(await screen.findByRole("heading", { name: "New OIDC Client" })).toBeTruthy();
    expect(screen.getByText("Enter details to generate a new key")).toBeTruthy();
  });

  it("blocks submission and flags the redirect URI when it is empty", async () => {
    const user = userEvent.setup();
    render(<CreateOIDC />);
    await user.click(screen.getByRole("button", { name: /Create/i }));
    await user.type(screen.getByPlaceholderText("Enter client name"), "My App");
    // Touch the redirect URI field to trigger onChange validation
    await user.click(screen.getByPlaceholderText("https://example.com/oidc"));
    await user.keyboard("a");
    await user.keyboard("{Backspace}");
    await user.click(screen.getByRole("button", { name: "Add" }));
    expect(await screen.findByText("Redirect URI is required")).toBeTruthy();
    expect(h.saveOidc).not.toHaveBeenCalled();
  });

  it("shows Device Flow before Redirect URI(s)", async () => {
    const user = userEvent.setup();
    render(<CreateOIDC />);
    await user.click(screen.getByRole("button", { name: /Create/i }));

    const deviceFlowLabel = screen.getByText("Device Flow");
    const redirectLabel = screen.getByText("Redirect URI(s)");

    expect(
      deviceFlowLabel.compareDocumentPosition(redirectLabel) & Node.DOCUMENT_POSITION_FOLLOWING,
    ).toBeTruthy();
  });

  it("creates a device-flow OIDC client without auth-code response metadata", async () => {
    const user = userEvent.setup();
    render(<CreateOIDC />);
    await user.click(screen.getByRole("button", { name: /Create/i }));
    await user.type(screen.getByPlaceholderText("Enter client name"), "My App");
    await user.click(screen.getByLabelText("Generate this OIDC client only for device flow"));
    expect(screen.queryByText("Redirect URI(s)")).toBeNull();
    expect(screen.queryByText("Auto Redirect")).toBeNull();
    await user.click(screen.getByRole("button", { name: "Add" }));

    await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
    const payload = h.saveOidc.mock.calls[0][0];
    expect(payload.clientDisplayName).toBe("My App");
    expect(payload.redirectUris).toEqual([]);
    expect(payload.isDeviceFlowClient).toBe(true);
    expect(payload.allowedResponseTypes).toEqual([]);
    expect(payload.isAutoRedirect).toBe(false);
    expect(h.showSuccessToast).toHaveBeenCalledWith({
      description: "OIDC Client created successfully",
    });
  });

  it("creates a standard OIDC client with code response metadata", async () => {
    const user = userEvent.setup();
    render(<CreateOIDC />);
    await user.click(screen.getByRole("button", { name: /Create/i }));
    await user.type(screen.getByPlaceholderText("Enter client name"), "My App");
    await user.type(
      screen.getByPlaceholderText("https://example.com/oidc"),
      "https://app.example.com/callback",
    );
    await user.click(screen.getByRole("button", { name: "Add" }));

    await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
    const payload = h.saveOidc.mock.calls[0][0];
    expect(payload.redirectUris).toEqual(["https://app.example.com/callback"]);
    expect(payload.isDeviceFlowClient).toBe(false);
    expect(payload.allowedResponseTypes).toEqual(["code"]);
    expect(payload).not.toHaveProperty("clientBrandColor");
    expect(payload).not.toHaveProperty("clientLogoUrl");
  });

  it("restores Auto Redirect unchecked after Device Flow is turned back off", async () => {
    const user = userEvent.setup();
    render(<CreateOIDC />);
    await user.click(screen.getByRole("button", { name: /Create/i }));
    await user.click(screen.getByLabelText("Redirect automatically after authentication"));
    expect(
      screen
        .getByLabelText("Redirect automatically after authentication")
        .getAttribute("aria-checked"),
    ).toBe("true");

    const deviceFlow = screen.getByLabelText("Generate this OIDC client only for device flow");
    await user.click(deviceFlow);
    expect(screen.queryByText("Auto Redirect")).toBeNull();

    await user.click(deviceFlow);
    expect(
      screen
        .getByLabelText("Redirect automatically after authentication")
        .getAttribute("aria-checked"),
    ).toBe("false");
  });

  it("adds another redirect URI input on demand", async () => {
    const user = userEvent.setup();
    render(<CreateOIDC />);
    await user.click(screen.getByRole("button", { name: /Create/i }));
    const before = screen.getAllByPlaceholderText("https://example.com/oidc").length;
    await user.click(screen.getByRole("button", { name: /Add Redirect URI/i }));
    expect(screen.getAllByPlaceholderText("https://example.com/oidc").length).toBe(before + 1);
  });

  it("loads and edits an existing OIDC client", async () => {
    const user = userEvent.setup();
    h.useGetAuthOidcCredential.mockReturnValue({
      data: {
        oIDCClientCredential: {
          clientDisplayName: "Existing OIDC",
          redirectUris: ["https://existing.example.com/cb"],
          scope: "openid",
          isActive: true,
          requirePkce: true,
          isDeviceFlowClient: true,
          isAutoRedirect: true,
        },
      },
      isLoading: false,
    });
    renderEditPage();
    expect(await screen.findByRole("heading", { level: 1, name: "Existing OIDC" })).toBeTruthy();
    await waitFor(() => expect(screen.getByDisplayValue("Existing OIDC")).toBeTruthy());
    expect(screen.queryByDisplayValue("https://existing.example.com/cb")).toBeNull();
    expect(
      screen
        .getByLabelText("Generate this OIDC client only for device flow")
        .getAttribute("aria-checked"),
    ).toBe("true");
    expect(screen.queryByText("Auto Redirect")).toBeNull();

    await user.click(screen.getByRole("button", { name: "Update" }));
    await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
    expect(h.saveOidc.mock.calls[0][0].itemId).toBe("oidc-1");
    expect(h.saveOidc.mock.calls[0][0].isDeviceFlowClient).toBe(true);
    expect(h.saveOidc.mock.calls[0][0].allowedResponseTypes).toEqual([]);
    expect(h.saveOidc.mock.calls[0][0].isAutoRedirect).toBe(false);
    expect(h.saveOidc.mock.calls[0][0]).not.toHaveProperty("clientBrandColor");
    expect(h.saveOidc.mock.calls[0][0]).not.toHaveProperty("clientLogoUrl");
    expect(h.showSuccessToast).toHaveBeenCalledWith({
      description: "OIDC Client updated successfully",
    });
    expect(await screen.findByText("OIDC client list")).toBeTruthy();
  });

  it("surfaces a server error when the save is not successful", async () => {
    const user = userEvent.setup();
    h.saveOidc.mockResolvedValue({ isSuccess: false, error: "bad request" });
    render(<CreateOIDC />);
    await user.click(screen.getByRole("button", { name: /Create/i }));
    await user.type(screen.getByPlaceholderText("Enter client name"), "My App");
    await user.type(
      screen.getByPlaceholderText("https://example.com/oidc"),
      "https://app.example.com/callback",
    );
    await user.click(screen.getByRole("button", { name: "Add" }));
    await waitFor(() => expect(h.showErrorToast).toHaveBeenCalledWith({ errors: "bad request" }));
  });

  describe("application type", () => {
    it("H1: create opens with Web application selected and the Web helper line", async () => {
      const user = userEvent.setup();
      await openCreate(user);
      expect(screen.getByText("Application type")).toBeTruthy();
      expect(isChecked(radio("Web application"))).toBe(true);
      expect(isChecked(radio("Mobile app"))).toBe(false);
      expect(radio("Web application").id).toBe("applicationType-web");
      expect(radio("Mobile app").id).toBe("applicationType-mobile");
      expect(screen.getByText(WEB_HELPER)).toBeTruthy();
      expect(screen.queryByText(MOBILE_HELPER)).toBeNull();
      expect(screen.getByPlaceholderText(WEB_PLACEHOLDER)).toBeTruthy();
    });

    it("places Application type between Device Flow and Redirect URI(s)", async () => {
      const user = userEvent.setup();
      await openCreate(user);
      const deviceFlow = screen.getByText("Device Flow");
      const appType = screen.getByText("Application type");
      const redirect = screen.getByText("Redirect URI(s)");
      expect(
        deviceFlow.compareDocumentPosition(appType) & Node.DOCUMENT_POSITION_FOLLOWING,
      ).toBeTruthy();
      expect(
        appType.compareDocumentPosition(redirect) & Node.DOCUMENT_POSITION_FOLLOWING,
      ).toBeTruthy();
    });

    it("labels the Application type group and describes it with the helper text", async () => {
      const user = userEvent.setup();
      await openCreate(user);
      const group = screen.getByRole("radiogroup", { name: /application type/i });
      expect(screen.getByText("Application type").getAttribute("for")).toBe(group.id);
      const describedBy = group.getAttribute("aria-describedby") ?? "";
      const helper = screen.getByText(WEB_HELPER);
      expect(helper.id).toBeTruthy();
      expect(describedBy.split(" ")).toContain(helper.id);
      await user.click(radio("Mobile app"));
      expect(screen.getByText(MOBILE_HELPER).id).toBe(helper.id);
    });

    it("H2: Mobile locks PKCE, hides Identity Provider, swaps placeholder and helper", async () => {
      const user = userEvent.setup();
      await openCreate(user);
      await user.click(radio("Mobile app"));
      expect(isChecked(radio("Mobile app"))).toBe(true);
      const pkce = screen.getByLabelText("Required for mobile apps");
      expect(pkce.getAttribute("aria-checked")).toBe("true");
      expect((pkce as HTMLButtonElement).disabled).toBe(true);
      expect(screen.getByText("Required for mobile apps").className).toContain(
        "cursor-not-allowed text-sm text-muted-foreground",
      );
      expect(screen.queryByText("Identity Provider")).toBeNull();
      expect(screen.getByPlaceholderText(MOBILE_PLACEHOLDER)).toBeTruthy();
      expect(screen.queryByPlaceholderText(WEB_PLACEHOLDER)).toBeNull();
      expect(screen.getByText(MOBILE_HELPER)).toBeTruthy();
      expect(screen.queryByText(WEB_HELPER)).toBeNull();
    });

    it("H3 / Example 2: saves a Mobile app client with an app-scheme URI", async () => {
      const user = userEvent.setup();
      // IAM creates no secret for a public client.
      h.saveOidc.mockResolvedValue({ isSuccess: true, itemId: "oidc-new", clientSecret: null });
      await openCreate(user);
      await user.type(screen.getByPlaceholderText("Enter client name"), "Klax");
      await user.click(radio("Mobile app"));
      await user.type(uriInput(), "com.klaxai.app://login/callback");
      await user.click(submitButton());
      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload()).toMatchObject({
        clientDisplayName: "Klax",
        clientType: "public",
        useTokensCookie: false,
        requirePkce: true,
        registerAsIdentityProvider: false,
        redirectUris: ["com.klaxai.app://login/callback"],
        isDeviceFlowClient: false,
        itemId: "",
      });
      expect(h.showSuccessToast).toHaveBeenCalledWith({
        description: "OIDC Client created successfully",
      });
      await waitFor(() =>
        expect(screen.queryByRole("heading", { name: "New OIDC Client" })).toBeNull(),
      );
      expect(screen.queryByRole("dialog", SECRET_DIALOG)).toBeNull();
    });

    it("shows the secret of a new Web client once", async () => {
      const user = userEvent.setup();
      h.saveOidc.mockResolvedValue({ isSuccess: true, itemId: "oidc-new", clientSecret: "s3cret" });
      await openCreate(user);
      await user.type(screen.getByPlaceholderText("Enter client name"), "Portal");
      await user.type(uriInput(), "https://portal.example.com/cb");
      await user.click(submitButton());
      const dialog = await screen.findByRole("dialog", SECRET_DIALOG);
      expect(within(dialog).getByText("s3cret")).toBeTruthy();
    });

    it("H4: Mobile accepts an https redirect URI on a public domain", async () => {
      const user = userEvent.setup();
      await openCreate(user);
      await user.type(screen.getByPlaceholderText("Enter client name"), "Klax");
      await user.click(radio("Mobile app"));
      await user.type(uriInput(), "https://klax.example.com/callback");
      expect(screen.queryByText(MOBILE_INVALID_MESSAGE)).toBeNull();
      await user.click(submitButton());
      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload().redirectUris).toEqual(["https://klax.example.com/callback"]);
      expect(lastPayload().clientType).toBe("public");
    });

    it("H5 / Example 1: saves a new Web client as confidential with cookie delivery", async () => {
      const user = userEvent.setup();
      await openCreate(user);
      await user.type(screen.getByPlaceholderText("Enter client name"), "Portal");
      await user.type(uriInput(), "https://portal.example.com/callback");
      await user.click(submitButton());
      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload()).toEqual({
        redirectUris: ["https://portal.example.com/callback"],
        scope: "openid",
        isAutoRedirect: false,
        isActive: true,
        clientType: "confidential",
        useTokensCookie: true,
        requirePkce: true,
        registerAsIdentityProvider: true,
        isDeviceFlowClient: false,
        allowedResponseTypes: ["code"],
        itemId: "",
        clientDisplayName: "Portal",
        loginPolicy: { method: "default", providers: "default", selectedProviderIds: [] },
      });
    });

    it("H6 / Example 6: edit of a stored public, no-cookie client preselects Mobile app", async () => {
      const user = userEvent.setup();
      mockCredential({
        clientType: "public",
        useTokensCookie: false,
        isDeviceFlowClient: false,
        registerAsIdentityProvider: false,
      });
      await openEdit(user);
      expect(isChecked(radio("Mobile app"))).toBe(true);
      expect(screen.getByLabelText("Required for mobile apps").getAttribute("aria-checked")).toBe(
        "true",
      );
      expect(screen.queryByText("Identity Provider")).toBeNull();
    });

    it.each([
      ["public + cookie", { clientType: "public", useTokensCookie: true }],
      ["confidential + no cookie", { clientType: "confidential", useTokensCookie: false }],
      ["null client type", { clientType: null, useTokensCookie: false }],
      ["missing fields", {}],
    ])("H7: edit of a %s client preselects Web application", async (_label, stored) => {
      const user = userEvent.setup();
      mockCredential(stored);
      await openEdit(user);
      expect(isChecked(radio("Web application"))).toBe(true);
      expect(screen.getByLabelText("Register as a Blocks OIDC identity provider")).toBeTruthy();
    });

    it.each([
      ["confidential", "confidential", false],
      ["null", null, true],
    ])(
      "H8: edit loaded as Web resends the stored %s client type unchanged",
      async (_label, clientType, useTokensCookie) => {
        const user = userEvent.setup();
        mockCredential({ clientType, useTokensCookie });
        await openEdit(user);
        await user.clear(screen.getByDisplayValue("Existing"));
        await user.type(screen.getByPlaceholderText("Enter client name"), "Renamed");
        await user.click(submitButton("Update"));
        await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
        expect(lastPayload()).toHaveProperty("clientType", clientType);
        expect(lastPayload().useTokensCookie).toBe(useTokensCookie);
        expect(lastPayload().clientDisplayName).toBe("Renamed");
        expect(lastPayload().itemId).toBe("oidc-1");
        expect(lastPayload().registerAsIdentityProvider).toBe(true);
      },
    );

    it("C6 / Example 5: edit of a public cookie client as Web resends public and true", async () => {
      const user = userEvent.setup();
      mockCredential({ clientType: "public", useTokensCookie: true });
      await openEdit(user);
      expect(isChecked(radio("Web application"))).toBe(true);
      await user.type(screen.getByDisplayValue("Existing"), " SPA");
      await user.click(submitButton("Update"));
      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload().clientType).toBe("public");
      expect(lastPayload().useTokensCookie).toBe(true);
    });

    it("C7: a GET without clientType or useTokensCookie preselects Web and resends null and true", async () => {
      const user = userEvent.setup();
      mockCredential();
      await openEdit(user);
      expect(isChecked(radio("Web application"))).toBe(true);
      await user.click(submitButton("Update"));
      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload()).toHaveProperty("clientType", null);
      expect(lastPayload().useTokensCookie).toBe(true);
    });

    it("H9: switching a loaded Mobile client to Web sends confidential and true", async () => {
      const user = userEvent.setup();
      mockCredential({
        clientType: "public",
        useTokensCookie: false,
        registerAsIdentityProvider: false,
        redirectUris: ["https://klax.example.com/cb"],
      });
      await openEdit(user);
      await user.click(radio("Web application"));
      await user.click(submitButton("Update"));
      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload().clientType).toBe("confidential");
      expect(lastPayload().useTokensCookie).toBe(true);
      expect(lastPayload().requirePkce).toBe(true);
      expect(lastPayload().registerAsIdentityProvider).toBe(false);
      expect(h.showSuccessToast).toHaveBeenCalledWith({ description: UPDATED_ROTATE });
    });

    it.each([
      ["public", { clientType: "Public", useTokensCookie: true }],
      ["confidential", { clientType: "confidential" }],
      ["device-flow", { clientType: "public", isDeviceFlowClient: true }],
    ])("keeps the plain message when a %s client stays one", async (_label, stored) => {
      const user = userEvent.setup();
      mockCredential(stored);
      await openEdit(user);
      await user.click(submitButton("Update"));
      await waitFor(() =>
        expect(h.showSuccessToast).toHaveBeenCalledWith({ description: UPDATED }),
      );
    });

    it("edit still Mobile sends public, false, PKCE and no identity provider", async () => {
      const user = userEvent.setup();
      mockCredential({ clientType: "public", useTokensCookie: false, requirePkce: false });
      await openEdit(user);
      await user.click(submitButton("Update"));
      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload()).toMatchObject({
        clientType: "public",
        useTokensCookie: false,
        requirePkce: true,
        registerAsIdentityProvider: false,
      });
    });

    it("edit loaded Web switched to Mobile sends the Mobile values", async () => {
      const user = userEvent.setup();
      mockCredential({ clientType: "confidential", useTokensCookie: true });
      await openEdit(user);
      await user.click(radio("Mobile app"));
      await user.click(submitButton("Update"));
      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload()).toMatchObject({
        clientType: "public",
        useTokensCookie: false,
        requirePkce: true,
        registerAsIdentityProvider: false,
      });
    });

    it("H10: Device Flow hides Application type; create omits clientType and sends cookie delivery", async () => {
      const user = userEvent.setup();
      await openCreate(user);
      await user.type(screen.getByPlaceholderText("Enter client name"), "TV");
      await user.click(screen.getByLabelText("Generate this OIDC client only for device flow"));
      expect(screen.queryByText("Application type")).toBeNull();
      expect(screen.queryByRole("radiogroup", { name: /application type/i })).toBeNull();
      await user.click(submitButton());
      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload()).not.toHaveProperty("clientType");
      expect(lastPayload()).toMatchObject({
        useTokensCookie: true,
        requirePkce: false,
        registerAsIdentityProvider: false,
        isDeviceFlowClient: true,
        redirectUris: [],
        allowedResponseTypes: [],
        isAutoRedirect: false,
      });
    });

    it("H10: device-flow edit resends the stored clientType and useTokensCookie", async () => {
      const user = userEvent.setup();
      mockCredential({ isDeviceFlowClient: true, clientType: "public", useTokensCookie: false });
      await openEdit(user);
      expect(screen.queryByText("Application type")).toBeNull();
      await user.click(submitButton("Update"));
      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload()).toMatchObject({
        clientType: "public",
        useTokensCookie: false,
        requirePkce: false,
        registerAsIdentityProvider: false,
        isDeviceFlowClient: true,
      });
    });

    it("C11: Device Flow while Mobile sends the device-flow payload; unticking restores Mobile", async () => {
      const user = userEvent.setup();
      await openCreate(user);
      await user.type(screen.getByPlaceholderText("Enter client name"), "TV");
      await user.click(radio("Mobile app"));
      const deviceFlow = screen.getByLabelText("Generate this OIDC client only for device flow");
      await user.click(deviceFlow);
      expect(screen.queryByRole("radiogroup", { name: /application type/i })).toBeNull();
      expect(screen.queryByText("Redirect URI(s)")).toBeNull();
      await user.click(deviceFlow);
      expect(isChecked(radio("Mobile app"))).toBe(true);
      expect(screen.getByPlaceholderText(MOBILE_PLACEHOLDER)).toBeTruthy();
      await user.click(deviceFlow);
      await user.click(submitButton());
      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload()).not.toHaveProperty("clientType");
      expect(lastPayload()).toMatchObject({
        isDeviceFlowClient: true,
        useTokensCookie: true,
        requirePkce: false,
        registerAsIdentityProvider: false,
        redirectUris: [],
      });
    });

    it("H11: edit loads through one stable GET query and each save posts once", async () => {
      const user = userEvent.setup();
      mockCredential();
      renderEditPage();
      await waitFor(() => expect(screen.getByDisplayValue("Existing")).toBeTruthy());
      expect(h.useGetAuthOidcCredential.mock.calls.every(([, enabled]) => enabled === true)).toBe(
        true,
      );
      const enabledCalls = h.useGetAuthOidcCredential.mock.calls.filter(([, enabled]) => enabled);
      expect(enabledCalls.length).toBeGreaterThan(0);
      enabledCalls.forEach(([args]) =>
        expect(args).toEqual({ projectKey: "tenant-1", clientId: "oidc-1" }),
      );
      await user.click(submitButton("Update"));
      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(h.saveOidc).toHaveBeenCalledTimes(1);
    });

    it("H12: a saved Mobile client reopens as Mobile app with the same redirect URIs", async () => {
      const user = userEvent.setup();
      mockCredential({
        clientType: "public",
        useTokensCookie: false,
        redirectUris: ["com.klaxai.app://login/callback", "https://klax.example.com/cb"],
      });
      await openEdit(user);
      expect(isChecked(radio("Mobile app"))).toBe(true);
      expect(screen.getByDisplayValue("com.klaxai.app://login/callback")).toBeTruthy();
      expect(screen.getByDisplayValue("https://klax.example.com/cb")).toBeTruthy();
      expect(screen.queryByText(MOBILE_INVALID_MESSAGE)).toBeNull();
      await waitFor(() => expect(submitButton("Update").disabled).toBe(false));
    });

    it("C1 / Example 3: Web with an app-scheme URI shows the message and stays disabled", async () => {
      const user = userEvent.setup();
      await openCreate(user);
      await user.type(screen.getByPlaceholderText("Enter client name"), "Klax");
      await user.type(uriInput(), "com.klaxai.app://login/callback");
      expect(await screen.findByText(WEB_APP_SCHEME_MESSAGE)).toBeTruthy();
      expect(submitButton().disabled).toBe(true);
      await user.click(submitButton());
      expect(h.saveOidc).not.toHaveBeenCalled();
    });

    it.each([
      ["C2 / Example 4 (no dot)", "myapp://callback"],
      ["C3 (javascript:)", "javascript:alert(1)"],
      ["C3 (data:)", "data:text/html,x"],
      ["C4 (fragment)", "com.blocks.e2e.app://cb#x"],
    ])("%s: Mobile shows the Mobile invalid message and sends nothing", async (_label, value) => {
      const user = userEvent.setup();
      await openCreate(user);
      await user.type(screen.getByPlaceholderText("Enter client name"), "Klax");
      await user.click(radio("Mobile app"));
      await user.type(uriInput(), value);
      expect(await screen.findByText(MOBILE_INVALID_MESSAGE)).toBeTruthy();
      expect(submitButton().disabled).toBe(true);
      await user.click(submitButton());
      expect(h.saveOidc).not.toHaveBeenCalled();
    });

    it("C5: Web with http on a non-localhost host shows the existing HTTPS message", async () => {
      const user = userEvent.setup();
      await openCreate(user);
      await user.type(screen.getByPlaceholderText("Enter client name"), "Portal");
      await user.type(uriInput(), "http://portal.example.com/cb");
      expect(await screen.findByText(HTTPS_MESSAGE)).toBeTruthy();
      expect(h.saveOidc).not.toHaveBeenCalled();
    });

    it("C8: an IAM 400 keeps the dialog open with the input kept", async () => {
      const user = userEvent.setup();
      h.saveOidc.mockResolvedValue({ isSuccess: false, error: { RedirectUris: "invalid" } });
      await openCreate(user);
      await user.type(screen.getByPlaceholderText("Enter client name"), "Klax");
      await user.click(radio("Mobile app"));
      await user.type(uriInput(), "com.klaxai.app://login/callback");
      await user.click(submitButton());
      await waitFor(() =>
        expect(h.showErrorToast).toHaveBeenCalledWith({ errors: { RedirectUris: "invalid" } }),
      );
      expect(h.showSuccessToast).not.toHaveBeenCalled();
      expect(screen.getByRole("heading", { name: "New OIDC Client" })).toBeTruthy();
      expect(screen.getByDisplayValue("Klax")).toBeTruthy();
      expect(uriInput().value).toBe("com.klaxai.app://login/callback");
      expect(isChecked(radio("Mobile app"))).toBe(true);
      await waitFor(() => expect(submitButton().disabled).toBe(false));
    });

    it("C8: a 403 rejection shows the error toast and keeps the dialog open", async () => {
      const user = userEvent.setup();
      h.saveOidc.mockRejectedValue({ errors: { Forbidden: "forbidden" } });
      await openCreate(user);
      await user.type(screen.getByPlaceholderText("Enter client name"), "Portal");
      await user.type(uriInput(), "https://portal.example.com/cb");
      await user.click(submitButton());
      await waitFor(() =>
        expect(h.showErrorToast).toHaveBeenCalledWith({ errors: { Forbidden: "forbidden" } }),
      );
      expect(screen.getByRole("heading", { name: "New OIDC Client" })).toBeTruthy();
      expect(uriInput().value).toBe("https://portal.example.com/cb");
    });

    it("C8: a network failure shows the generic error toast", async () => {
      const user = userEvent.setup();
      h.saveOidc.mockRejectedValue(new Error("network"));
      await openCreate(user);
      await user.type(screen.getByPlaceholderText("Enter client name"), "Portal");
      await user.type(uriInput(), "https://portal.example.com/cb");
      await user.click(submitButton());
      await waitFor(() =>
        expect(h.showErrorToast).toHaveBeenCalledWith({ errors: "Something went wrong" }),
      );
      expect(screen.getByDisplayValue("Portal")).toBeTruthy();
    });

    it("C9: switching Mobile to Web flags app-scheme entries at once and disables submit", async () => {
      const user = userEvent.setup();
      await openCreate(user);
      await user.type(screen.getByPlaceholderText("Enter client name"), "Klax");
      await user.click(radio("Mobile app"));
      await user.type(uriInput(), "com.klaxai.app://login/callback");
      await waitFor(() => expect(submitButton().disabled).toBe(false));
      await user.click(radio("Web application"));
      expect(await screen.findByText(WEB_APP_SCHEME_MESSAGE)).toBeTruthy();
      await waitFor(() => expect(submitButton().disabled).toBe(true));
      await user.click(radio("Mobile app"));
      await waitFor(() => expect(screen.queryByText(WEB_APP_SCHEME_MESSAGE)).toBeNull());
    });

    it("C10: switching back to Web re-enables PKCE and shows Identity Provider unchecked", async () => {
      const user = userEvent.setup();
      await openCreate(user);
      await user.click(screen.getByLabelText("Enabled"));
      expect(screen.getByLabelText("Enabled").getAttribute("aria-checked")).toBe("false");
      await user.click(radio("Mobile app"));
      await user.click(radio("Web application"));
      const pkce = screen.getByLabelText("Enabled") as HTMLButtonElement;
      expect(pkce.disabled).toBe(false);
      expect(pkce.getAttribute("aria-checked")).toBe("true");
      expect(screen.queryByText("Required for mobile apps")).toBeNull();
      expect(
        screen
          .getByLabelText("Register as a Blocks OIDC identity provider")
          .getAttribute("aria-checked"),
      ).toBe("false");
    });

    it("C12: a pending save keeps the submit disabled", async () => {
      const user = userEvent.setup();
      h.isPending = true;
      await openCreate(user);
      await user.type(screen.getByPlaceholderText("Enter client name"), "Portal");
      await user.type(uriInput(), "https://portal.example.com/cb");
      expect(submitButton().disabled).toBe(true);
      await user.click(submitButton());
      expect(h.saveOidc).not.toHaveBeenCalled();
    });

    it("C12: double-clicking save while the request is in flight posts once", async () => {
      const user = userEvent.setup();
      let resolveSave: (value: { isSuccess: boolean }) => void = () => {};
      h.saveOidc.mockImplementation(
        () =>
          new Promise((resolve) => {
            resolveSave = resolve;
          }),
      );
      await openCreate(user);
      await user.type(screen.getByPlaceholderText("Enter client name"), "Portal");
      await user.type(uriInput(), "https://portal.example.com/cb");
      await user.dblClick(submitButton());
      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(submitButton().disabled).toBe(true);
      resolveSave({ isSuccess: true });
      await waitFor(() => expect(h.showSuccessToast).toHaveBeenCalledTimes(1));
      expect(h.saveOidc).toHaveBeenCalledTimes(1);
    });

    it("uses the ui-kits radio group and label and no hard-coded colours", () => {
      const source = readFileSync(
        resolve(
          process.cwd(),
          "app/cross-modules/idp/authentication/components/create-oidc/oidc-client-fields.tsx",
        ),
        "utf8",
      );
      expect(source).toContain(
        'import { RadioGroup, RadioGroupItem } from "@/components/ui-kits/radio-group/radio-group";',
      );
      expect(source).toContain('import { Label } from "@/components/ui-kits/label/label";');
      expect(source).not.toMatch(/#[0-9a-fA-F]{3,8}\b|rgba?\(|hsl\(/);
      expect(source).not.toMatch(/(?:bg|text|border)-(?:red|blue|green|gray|slate|emerald)-\d/);
    });
  });
  describe("token lifetimes", () => {
    const ACCESS = "Access token lifetime in minutes";
    const IDLE = "Refresh token idle lifetime in minutes";
    const MAXIMUM = "Refresh token maximum lifetime in minutes";
    const lifetimeInput = (name: string) =>
      screen.getByRole("spinbutton", { name }) as HTMLInputElement;
    const PROJECT_MODE = "Use project settings";
    const CUSTOM_MODE = "Custom for this client";
    const modeRadio = (name: typeof PROJECT_MODE | typeof CUSTOM_MODE) =>
      screen.getByRole("radio", { name });
    const chooseCustom = (user: User) => user.click(modeRadio(CUSTOM_MODE));
    const mockProjectConfig = () =>
      h.useGetAuthConfig.mockReturnValue({
        data: {
          accessTokenValidForNumberMinutes: 60,
          refreshTokenValidForNumberMinutes: 1440,
          absoluteRefreshTokenValidForNumberMinutes: 43200,
        },
      });

    const mockClientWithLifetimes = (
      tokenLifetimes: unknown,
      credentialOverrides: Record<string, unknown> = {},
    ) =>
      h.useGetAuthOidcCredential.mockReturnValue({
        data: {
          oIDCClientCredential: {
            clientDisplayName: "Existing",
            redirectUris: ["https://existing.example.com/cb"],
            scope: "openid",
            isActive: true,
            requirePkce: true,
            isAutoRedirect: false,
            isDeviceFlowClient: false,
            registerAsIdentityProvider: true,
            allowedResponseTypes: ["code"],
            ...credentialOverrides,
          },
          ...(tokenLifetimes === undefined ? {} : { tokenLifetimes }),
        },
        isLoading: false,
      });

    const fillValidCreate = async (user: User) => {
      await user.type(screen.getByPlaceholderText("Enter client name"), "My App");
      await user.type(uriInput(), "https://app.example.com/callback");
    };

    it("opens on project settings with no inputs (H1)", async () => {
      const user = userEvent.setup();
      await openCreate(user);

      expect(screen.getByText("Token lifetimes")).toBeTruthy();
      expect(isChecked(modeRadio(PROJECT_MODE))).toBe(true);
      expect(screen.queryByRole("spinbutton", { name: ACCESS })).toBeNull();
      expect(screen.getByText("The values set for the whole project.")).toBeTruthy();
    });

    it("shows three empty inputs with notes when Custom is chosen", async () => {
      const user = userEvent.setup();
      await openCreate(user);
      await chooseCustom(user);

      for (const name of [ACCESS, IDLE, MAXIMUM]) {
        const input = lifetimeInput(name);
        expect(input.value).toBe("");
        expect(input.placeholder).toBe("Project setting");
      }
      expect(screen.getByText("Access token")).toBeTruthy();
      expect(screen.getByText("Refresh token – idle")).toBeTruthy();
      expect(screen.getByText("Refresh token – maximum")).toBeTruthy();
      expect(screen.getAllByText("Uses project setting.")).toHaveLength(3);
    });

    it("loads the project values only while the dialog is open", async () => {
      const user = userEvent.setup();
      render(<CreateOIDC />);
      expect(h.useGetAuthConfig).toHaveBeenLastCalledWith({ projectKey: "tenant-1" }, false);
      await user.click(screen.getByRole("button", { name: /Create/i }));
      expect(h.useGetAuthConfig).toHaveBeenLastCalledWith({ projectKey: "tenant-1" }, true);
    });

    it("shows the project values and starts Custom from them", async () => {
      const user = userEvent.setup();
      mockProjectConfig();
      await openCreate(user);

      expect(screen.getByText("Access 1 hour · Idle 1 day · Maximum 30 days")).toBeTruthy();
      await chooseCustom(user);
      expect(lifetimeInput(ACCESS).value).toBe("60");
      expect(lifetimeInput(IDLE).value).toBe("1440");
      expect(lifetimeInput(MAXIMUM).value).toBe("43200");
      expect(screen.getByText("= 1 hour · project: 1 hour")).toBeTruthy();

      await user.clear(lifetimeInput(ACCESS));
      await user.type(lifetimeInput(ACCESS), "30");
      expect(screen.getByText("= 30 min · project: 1 hour")).toBeTruthy();
    });

    it("clears this client's values when switched back to project settings", async () => {
      const user = userEvent.setup();
      mockClientWithLifetimes({
        accessTokenValidForNumberMinutes: 30,
        refreshTokenValidForNumberMinutes: 1440,
        absoluteRefreshTokenValidForNumberMinutes: 43200,
      });
      await openEdit(user);
      expect(isChecked(modeRadio(CUSTOM_MODE))).toBe(true);

      await user.click(modeRadio(PROJECT_MODE));
      expect(screen.queryByRole("spinbutton", { name: ACCESS })).toBeNull();
      await user.click(submitButton("Update"));

      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload().tokenLifetimes).toEqual({
        accessTokenValidForNumberMinutes: null,
        refreshTokenValidForNumberMinutes: null,
        absoluteRefreshTokenValidForNumberMinutes: null,
      });
    });

    it("leaves tokenLifetimes out when the inputs are untouched (H2, C9)", async () => {
      const user = userEvent.setup();
      await openCreate(user);
      await fillValidCreate(user);
      await user.click(submitButton("Add"));

      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload()).not.toHaveProperty("tokenLifetimes");
    });

    it("sends entered values as numbers on create (H3, H9)", async () => {
      const user = userEvent.setup();
      await openCreate(user);
      await fillValidCreate(user);
      await chooseCustom(user);
      await user.type(lifetimeInput(ACCESS), "30");
      await user.type(lifetimeInput(IDLE), "1440");
      await user.type(lifetimeInput(MAXIMUM), "43200");
      await user.click(submitButton("Add"));

      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload().tokenLifetimes).toEqual({
        accessTokenValidForNumberMinutes: 30,
        refreshTokenValidForNumberMinutes: 1440,
        absoluteRefreshTokenValidForNumberMinutes: 43200,
      });
      expect(h.showSuccessToast).toHaveBeenCalledWith({
        description: "OIDC Client created successfully",
      });
    });

    it("shows stored values on edit and sends nothing new when unchanged (H4)", async () => {
      const user = userEvent.setup();
      mockClientWithLifetimes({
        accessTokenValidForNumberMinutes: 30,
        refreshTokenValidForNumberMinutes: null,
        absoluteRefreshTokenValidForNumberMinutes: 43200,
      });
      await openEdit(user);

      expect(lifetimeInput(ACCESS).value).toBe("30");
      expect(lifetimeInput(IDLE).value).toBe("");
      expect(lifetimeInput(MAXIMUM).value).toBe("43200");

      await user.click(submitButton("Update"));
      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload()).not.toHaveProperty("tokenLifetimes");
    });

    it("sends all three when one value changes on edit (H5)", async () => {
      const user = userEvent.setup();
      mockClientWithLifetimes({
        accessTokenValidForNumberMinutes: 30,
        refreshTokenValidForNumberMinutes: null,
        absoluteRefreshTokenValidForNumberMinutes: 43200,
      });
      await openEdit(user);
      await user.clear(lifetimeInput(ACCESS));
      await user.type(lifetimeInput(ACCESS), "45");
      await user.click(submitButton("Update"));

      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload().tokenLifetimes).toEqual({
        accessTokenValidForNumberMinutes: 45,
        refreshTokenValidForNumberMinutes: null,
        absoluteRefreshTokenValidForNumberMinutes: 43200,
      });
    });

    it("sends three nulls when every value is cleared (H6)", async () => {
      const user = userEvent.setup();
      mockClientWithLifetimes({
        accessTokenValidForNumberMinutes: 30,
        refreshTokenValidForNumberMinutes: 1440,
        absoluteRefreshTokenValidForNumberMinutes: 43200,
      });
      await openEdit(user);
      for (const name of [ACCESS, IDLE, MAXIMUM]) await user.clear(lifetimeInput(name));
      await user.click(submitButton("Update"));

      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload().tokenLifetimes).toEqual({
        accessTokenValidForNumberMinutes: null,
        refreshTokenValidForNumberMinutes: null,
        absoluteRefreshTokenValidForNumberMinutes: null,
      });
    });

    it.each([undefined, null])(
      "keeps working when the response has tokenLifetimes %s (H7)",
      async (tokenLifetimes) => {
        const user = userEvent.setup();
        mockClientWithLifetimes(tokenLifetimes);
        await openEdit(user);

        expect(isChecked(modeRadio(PROJECT_MODE))).toBe(true);
        expect(screen.queryByRole("spinbutton", { name: ACCESS })).toBeNull();
        await user.click(submitButton("Update"));
        await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
        expect(lastPayload()).not.toHaveProperty("tokenLifetimes");
      },
    );

    it("shows and sends lifetimes for a device-flow client (H8)", async () => {
      const user = userEvent.setup();
      mockClientWithLifetimes(null, { isDeviceFlowClient: true, allowedResponseTypes: [] });
      await openEdit(user);
      await chooseCustom(user);
      await user.type(lifetimeInput(IDLE), "10080");
      await user.click(submitButton("Update"));

      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload().isDeviceFlowClient).toBe(true);
      expect(lastPayload().tokenLifetimes).toEqual({
        accessTokenValidForNumberMinutes: null,
        refreshTokenValidForNumberMinutes: 10080,
        absoluteRefreshTokenValidForNumberMinutes: null,
      });
    });

    it.each([
      [ACCESS, "0", "Access token lifetime must be between 1 and 1440 minutes."],
      [ACCESS, "1441", "Access token lifetime must be between 1 and 1440 minutes."],
      [IDLE, "525601", "Refresh token idle lifetime must be between 1 and 525600 minutes."],
      [MAXIMUM, "0", "Refresh token maximum lifetime must be between 1 and 525600 minutes."],
    ])("flags %s = %s and blocks saving (C1-C3)", async (name, value, message) => {
      const user = userEvent.setup();
      await openCreate(user);
      await fillValidCreate(user);
      await chooseCustom(user);
      await user.type(lifetimeInput(name), value);

      expect(await screen.findByText(message)).toBeTruthy();
      expect(submitButton("Add").disabled).toBe(true);
      expect(h.saveOidc).not.toHaveBeenCalled();
    });

    it("flags a maximum below the idle lifetime (C4)", async () => {
      const user = userEvent.setup();
      await openCreate(user);
      await fillValidCreate(user);
      await chooseCustom(user);
      await user.type(lifetimeInput(IDLE), "600");
      await user.type(lifetimeInput(MAXIMUM), "599");

      expect(
        await screen.findByText(
          "Refresh token maximum lifetime must be at least the refresh token idle lifetime.",
        ),
      ).toBeTruthy();
      expect(submitButton("Add").disabled).toBe(true);

      await user.type(lifetimeInput(MAXIMUM), "0");
      await waitFor(() => expect(submitButton("Add").disabled).toBe(false));
    });

    it("keeps the dialog and the values when the server rejects the save (C6)", async () => {
      const user = userEvent.setup();
      h.saveOidc.mockResolvedValue({
        isSuccess: false,
        error: {
          "TokenLifetimes.RefreshTokenValidForNumberMinutes":
            "Refresh token idle lifetime must not exceed the project's maximum refresh token lifetime (10080 minutes).",
        },
      });
      await openCreate(user);
      await fillValidCreate(user);
      await chooseCustom(user);
      await user.type(lifetimeInput(IDLE), "20000");
      await user.click(submitButton("Add"));

      await waitFor(() => expect(h.showErrorToast).toHaveBeenCalledTimes(1));
      expect(h.showErrorToast.mock.calls[0][0].errors).toHaveProperty(
        "TokenLifetimes.RefreshTokenValidForNumberMinutes",
      );
      expect(screen.getByRole("heading", { name: "New OIDC Client" })).toBeTruthy();
      expect(lifetimeInput(IDLE).value).toBe("20000");
    });

    it("resets the inputs when the create dialog is opened again (C7)", async () => {
      const user = userEvent.setup();
      await openCreate(user);
      await chooseCustom(user);
      await user.type(lifetimeInput(ACCESS), "30");
      await user.click(screen.getByRole("button", { name: "Cancel" }));
      await user.click(screen.getByRole("button", { name: /Create/i }));
      await screen.findByRole("heading", { name: "New OIDC Client" });

      expect(isChecked(modeRadio(PROJECT_MODE))).toBe(true);
      await chooseCustom(user);
      expect(lifetimeInput(ACCESS).value).toBe("");
    });

    it("shows a bad stored value and flags it (C11)", async () => {
      const user = userEvent.setup();
      mockClientWithLifetimes({
        accessTokenValidForNumberMinutes: 0,
        refreshTokenValidForNumberMinutes: null,
        absoluteRefreshTokenValidForNumberMinutes: null,
      });
      await openEdit(user);

      expect(lifetimeInput(ACCESS).value).toBe("0");
      expect(
        await screen.findByText("Access token lifetime must be between 1 and 1440 minutes."),
      ).toBeTruthy();
      expect(submitButton("Update").disabled).toBe(true);
      await user.click(submitButton("Update"));
      expect(h.saveOidc).not.toHaveBeenCalled();
    });

    it("reaches each input by keyboard with its accessible name (C10)", async () => {
      const user = userEvent.setup();
      await openCreate(user);
      await chooseCustom(user);
      lifetimeInput(ACCESS).focus();
      expect(document.activeElement).toBe(lifetimeInput(ACCESS));
      await user.tab();
      expect(document.activeElement).toBe(lifetimeInput(IDLE));
      await user.tab();
      expect(document.activeElement).toBe(lifetimeInput(MAXIMUM));
    });

    it("builds the block from the form kit inputs only (H10)", () => {
      const source = readFileSync(
        resolve(
          process.cwd(),
          "app/cross-modules/idp/authentication/components/create-oidc/oidc-client-fields.tsx",
        ),
        "utf8",
      );
      expect(source).toContain('import { Input } from "@/components/ui-kits/input/input";');
      expect(source).toContain("CREATE_OIDC.PLACEHOLDER_PROJECT_SETTING");
      expect(source).toContain("CREATE_OIDC.MODE_CUSTOM");
      expect(source).not.toContain("Leave a field empty to use the project setting.");
    });
  });
  describe("sign-in policy", () => {
    const provider = (
      itemId: string,
      displayName: string,
      extra: Record<string, unknown> = {},
    ) => ({
      itemId,
      displayName,
      provider: displayName.toLowerCase(),
      providerType: "social",
      isActive: true,
      ...extra,
    });

    const mockProviders = (list: unknown[]) =>
      h.useGetIdentityProviders.mockReturnValue({ data: { isSuccess: true, data: list } });

    const mockTenantPolicy = (overrides: Record<string, boolean> = {}) =>
      h.useGetTenantLoginPolicy.mockReturnValue({
        data: {
          isSuccess: true,
          loginPolicy: {
            allowEmbedded: true,
            allowOidc: true,
            allowPassword: true,
            allowSocial: true,
            allowEmailOtp: false,
            ...overrides,
          },
        },
      });

    const methodRadioNames = { Default: /Default/, Password: /Password/, Social: /Social/ };
    const providersRadioNames = { Default: /Default/, Selected: /Selected/ };
    const methodRadio = (name: keyof typeof methodRadioNames) =>
      within(screen.getByRole("radiogroup", { name: "Sign-in method" })).getByRole("radio", {
        name: methodRadioNames[name],
      });
    const providersRadio = (name: keyof typeof providersRadioNames) =>
      within(screen.getByRole("radiogroup", { name: "Social providers" })).getByRole("radio", {
        name: providersRadioNames[name],
      });
    const entryRadio = (name: RegExp) => screen.getByRole("radio", { name }) as HTMLButtonElement;
    const fillValidCreate = async (user: User) => {
      await user.type(screen.getByPlaceholderText("Enter client name"), "My App");
      await user.type(uriInput(), "https://app.example.com/callback");
    };

    beforeEach(() => {
      mockTenantPolicy();
      mockProviders([provider("p1", "Google"), provider("p2", "GitHub")]);
    });

    it("starts on Default / Default and sends it", async () => {
      const user = userEvent.setup();
      await openCreate(user);
      expect(isChecked(methodRadio("Default"))).toBe(true);
      expect(isChecked(providersRadio("Default"))).toBe(true);
      await fillValidCreate(user);
      await user.click(submitButton());
      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload().loginPolicy).toEqual({
        method: "default",
        providers: "default",
        selectedProviderIds: [],
      });
    });

    it("disables the options the project turned off", async () => {
      mockTenantPolicy({ allowPassword: false });
      const user = userEvent.setup();
      await openCreate(user);
      expect((methodRadio("Password") as HTMLButtonElement).disabled).toBe(true);
      expect((methodRadio("Social") as HTMLButtonElement).disabled).toBe(false);
      expect(screen.getAllByText("Turned off for this project")).toHaveLength(1);
    });

    it("disables Social when the project turned social off", async () => {
      mockTenantPolicy({ allowSocial: false });
      const user = userEvent.setup();
      await openCreate(user);
      expect((methodRadio("Social") as HTMLButtonElement).disabled).toBe(true);
      expect((methodRadio("Password") as HTMLButtonElement).disabled).toBe(false);
    });

    it("blocks Save when Selected has no provider checked", async () => {
      const user = userEvent.setup();
      await openCreate(user);
      await fillValidCreate(user);
      await user.click(providersRadio("Selected"));
      expect(
        await screen.findByText("Select at least one provider, or choose Default."),
      ).toBeTruthy();
      await waitFor(() => expect(submitButton().disabled).toBe(true));
      expect(h.saveOidc).not.toHaveBeenCalled();
    });

    it("lists social providers only, switched-off entries unpickable, and sends the picked one", async () => {
      mockProviders([
        provider("p1", "Google"),
        provider("p2", "GitHub", { isActive: false }),
        provider("p3", "Corp SSO", { providerType: "oidc" }),
      ]);
      const user = userEvent.setup();
      await openCreate(user);
      await fillValidCreate(user);
      await user.click(providersRadio("Selected"));
      expect(entryRadio(/^GitHub/).disabled).toBe(true);
      expect(screen.getByText("Turned off")).toBeTruthy();
      expect(screen.queryByRole("radio", { name: /Corp SSO/ })).toBeNull();
      await user.click(entryRadio(/^Google/));
      await waitFor(() => expect(submitButton().disabled).toBe(false));
      await user.click(submitButton());
      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload().loginPolicy).toEqual({
        method: "default",
        providers: "selected",
        selectedProviderIds: ["p1"],
      });
    });

    it("keeps at most one entry per provider, and Don't offer removes it", async () => {
      mockProviders([
        provider("g1", "Staff", { provider: "google" }),
        provider("g2", "Customers", { provider: "google" }),
        provider("m1", "Contoso", { provider: "microsoft" }),
      ]);
      const user = userEvent.setup();
      await openCreate(user);
      await fillValidCreate(user);
      await user.click(providersRadio("Selected"));
      const google = within(screen.getByRole("radiogroup", { name: "Google" }));
      const microsoft = within(screen.getByRole("radiogroup", { name: "Microsoft" }));

      await user.click(google.getByRole("radio", { name: /^Staff/ }));
      await user.click(microsoft.getByRole("radio", { name: /^Contoso/ }));
      await user.click(google.getByRole("radio", { name: /^Customers/ }));
      expect(isChecked(google.getByRole("radio", { name: /^Staff/ }))).toBe(false);
      await user.click(microsoft.getByRole("radio", { name: /^Don't offer Microsoft/ }));

      await waitFor(() => expect(submitButton().disabled).toBe(false));
      await user.click(submitButton());
      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload().loginPolicy.selectedProviderIds).toEqual(["g2"]);
    });

    it("says on Default when a provider has several active entries", async () => {
      mockProviders([
        provider("g1", "Staff", { provider: "google" }),
        provider("g2", "Customers", { provider: "google" }),
        provider("g3", "Old", { provider: "google", isActive: false }),
        provider("m1", "Contoso", { provider: "microsoft" }),
      ]);
      const user = userEvent.setup();
      await openCreate(user);
      expect(screen.getByText(/^Google has 2 active entries\./)).toBeTruthy();
      expect(screen.queryByText(/^Microsoft has/)).toBeNull();
    });

    it("hides the provider choice for Password only and sends no providers", async () => {
      const user = userEvent.setup();
      await openCreate(user);
      await fillValidCreate(user);
      await user.click(providersRadio("Selected"));
      await user.click(methodRadio("Password"));
      expect(screen.queryByRole("radiogroup", { name: "Social providers" })).toBeNull();
      await waitFor(() => expect(submitButton().disabled).toBe(false));
      await user.click(submitButton());
      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload().loginPolicy).toEqual({
        method: "password",
        providers: "default",
        selectedProviderIds: [],
      });
    });

    it("hides the section and sends no loginPolicy for a device-flow client", async () => {
      const user = userEvent.setup();
      await openCreate(user);
      await user.type(screen.getByPlaceholderText("Enter client name"), "My App");
      await user.click(screen.getByLabelText("Generate this OIDC client only for device flow"));
      expect(screen.queryByText("Sign-in")).toBeNull();
      await user.click(submitButton());
      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload()).not.toHaveProperty("loginPolicy");
    });

    it("loads the stored policy on edit and sends it back", async () => {
      mockCredential();
      h.useGetAuthOidcCredential.mockReturnValue({
        data: {
          ...h.useGetAuthOidcCredential().data,
          loginPolicy: { method: "social", providers: "selected", selectedProviderIds: ["p2"] },
        },
        isLoading: false,
      });
      const user = userEvent.setup();
      await openEdit(user);
      expect(isChecked(methodRadio("Social"))).toBe(true);
      expect(isChecked(providersRadio("Selected"))).toBe(true);
      expect(entryRadio(/^GitHub/).getAttribute("aria-checked")).toBe("true");
      await user.click(submitButton("Update"));
      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(lastPayload().loginPolicy).toEqual({
        method: "social",
        providers: "selected",
        selectedProviderIds: ["p2"],
      });
    });

    it("treats a null stored policy as Default / Default on edit", async () => {
      mockCredential();
      h.useGetAuthOidcCredential.mockReturnValue({
        data: { ...h.useGetAuthOidcCredential().data, loginPolicy: null },
        isLoading: false,
      });
      const user = userEvent.setup();
      await openEdit(user);
      expect(isChecked(methodRadio("Default"))).toBe(true);
      expect(isChecked(providersRadio("Default"))).toBe(true);
    });

    it("drops a stored provider that is no longer enabled", async () => {
      mockProviders([provider("p1", "Google")]);
      mockCredential();
      h.useGetAuthOidcCredential.mockReturnValue({
        data: {
          ...h.useGetAuthOidcCredential().data,
          loginPolicy: { method: "default", providers: "selected", selectedProviderIds: ["gone"] },
        },
        isLoading: false,
      });
      const user = userEvent.setup();
      await openEdit(user);
      expect(
        await screen.findByText("Select at least one provider, or choose Default."),
      ).toBeTruthy();
      expect(submitButton("Update").disabled).toBe(true);
    });
  });
});
