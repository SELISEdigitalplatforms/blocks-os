import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({
  deleteOidc: vi.fn(),
  saveOidc: vi.fn(),
  rotateSecret: vi.fn(),
  showErrorToast: vi.fn(),
  showSuccessToast: vi.fn(),
}));

vi.mock("@seliseblocks/genesis-os", async (importOriginal) => {
  const Passthrough = ({ children }: { children?: React.ReactNode }) => <>{children}</>;
  return {
    ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
    useProjectStore: () => ({ selectedProject: { tenantId: "t1" } }),
    // the ui-kit tooltip re-exports these from blocks-kit
    Tooltip: Passthrough,
    TooltipTrigger: Passthrough,
    TooltipContent: Passthrough,
    TooltipProvider: Passthrough,
  };
});
vi.mock("@blocks-idp/authentication/hooks/use-auth-oidc", () => ({
  useDeleteAuthOidc: () => ({ mutateAsync: h.deleteOidc, isPending: false }),
  useRotateAuthOidcSecret: () => ({ mutateAsync: h.rotateSecret, isPending: false }),
  useSaveAuthOidc: () => ({ mutateAsync: h.saveOidc, isPending: false }),
}));
vi.mock("@/hooks/use-toast", () => ({
  showErrorToast: h.showErrorToast,
  showSuccessToast: h.showSuccessToast,
}));
vi.mock("../oidc-client-page/oidc-client-edit-link", () => ({
  OidcClientEditLink: () => <button type="button">edit-oidc</button>,
}));

import { OIDCCard } from "./oidc-card";
import { WithGrants } from "@/test-utils/test-providers/feature-access";
import type { IOidcClientLoginPolicy } from "@blocks-idp/authentication/models/login-policy.model";

const makeItem = (overrides = {}) => ({
  itemId: "oidc-123",
  clientDisplayName: "Portal",
  clientSecret: "sek-ret",
  createdDate: "2024-01-15T00:00:00Z",
  redirectUris: ["https://portal/cb"],
  allowedResponseTypes: ["code"],
  scope: "openid profile",
  requirePkce: true,
  isAutoRedirect: false,
  isActive: true,
  ...overrides,
});

const renderCard = (item = makeItem(), loginPolicy?: IOidcClientLoginPolicy) =>
  render(
    <table>
      <tbody>
        <OIDCCard oidc={item as never} loginPolicy={loginPolicy} />
      </tbody>
    </table>,
  );

describe("OIDCCard", () => {
  beforeEach(() => vi.clearAllMocks());

  it("never renders a secret that the item somehow carries", () => {
    renderCard();
    expect(screen.queryByText(/sek-ret/)).toBeNull();
    expect(screen.queryByText("Client Secret")).toBeNull();
  });

  it("renders the client label, id and detail rows expanded", () => {
    renderCard();
    expect(screen.getAllByText("Portal").length).toBeGreaterThan(0);
    // Client ids are masked for display: first and last 4 characters only.
    expect(screen.queryByText("oidc-123")).toBeNull();
    expect(screen.getAllByText("oi********").length).toBeGreaterThan(0);
    expect(screen.getByText("Client Id")).toBeTruthy();
    expect(screen.getByText("Redirect URI(s)")).toBeTruthy();
    expect(screen.getByText("openid profile")).toBeTruthy();
  });

  it("keeps the OIDC tag and adds a Device Flow tag for device-flow clients", () => {
    renderCard(makeItem({ isDeviceFlowClient: true }));

    expect(screen.getByText("OIDC")).toBeTruthy();
    expect(screen.getByText("Device Flow")).toBeTruthy();
  });

  it("shows an Active status badge for active clients", () => {
    renderCard();
    expect(screen.getByText("Active")).toBeTruthy();
    expect(screen.getByRole("button", { name: "Disable OIDC client" })).toBeTruthy();
  });

  it("shows an Inactive status badge and an enable action for inactive clients", () => {
    renderCard(makeItem({ isActive: false }));
    expect(screen.getByText("Inactive")).toBeTruthy();
    expect(screen.getByRole("button", { name: "Enable OIDC client" })).toBeTruthy();
  });

  it("disables the client after confirmation, resending its configuration", async () => {
    h.saveOidc.mockResolvedValueOnce({ isSuccess: true });
    const user = userEvent.setup();
    renderCard();
    await user.click(screen.getByRole("button", { name: "Disable OIDC client" }));
    await user.click(await screen.findByRole("button", { name: "Disable" }));
    await waitFor(() =>
      expect(h.saveOidc).toHaveBeenCalledWith(
        expect.objectContaining({
          itemId: "oidc-123",
          clientDisplayName: "Portal",
          redirectUris: ["https://portal/cb"],
          scope: "openid profile",
          requirePkce: true,
          allowedResponseTypes: ["code"],
          isActive: false,
        }),
      ),
    );
    expect(h.showSuccessToast).toHaveBeenCalledWith({
      description: "OIDC client disabled successfully",
    });
  });

  it("resends the stored clientType and useTokensCookie on a status toggle", async () => {
    h.saveOidc.mockResolvedValueOnce({ isSuccess: true });
    const user = userEvent.setup();
    renderCard(makeItem({ clientType: "confidential", useTokensCookie: true }));
    await user.click(screen.getByRole("button", { name: "Disable OIDC client" }));
    await user.click(await screen.findByRole("button", { name: "Disable" }));
    await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
    expect(h.saveOidc.mock.calls[0][0]).toMatchObject({
      clientType: "confidential",
      useTokensCookie: true,
      isActive: false,
    });
  });

  it("keeps a Mobile app client public with tokens in the response after a status toggle", async () => {
    h.saveOidc.mockResolvedValueOnce({ isSuccess: true });
    const user = userEvent.setup();
    renderCard(
      makeItem({
        clientType: "public",
        useTokensCookie: false,
        registerAsIdentityProvider: false,
        redirectUris: ["com.klaxai.app://login/callback"],
      }),
    );
    await user.click(screen.getByRole("button", { name: "Disable OIDC client" }));
    await user.click(await screen.findByRole("button", { name: "Disable" }));
    await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
    expect(h.saveOidc.mock.calls[0][0]).toMatchObject({
      clientType: "public",
      useTokensCookie: false,
      requirePkce: true,
      registerAsIdentityProvider: false,
      redirectUris: ["com.klaxai.app://login/callback"],
      isActive: false,
    });
  });

  it("enables an inactive client after confirmation", async () => {
    h.saveOidc.mockResolvedValueOnce({ isSuccess: true });
    const user = userEvent.setup();
    renderCard(makeItem({ isActive: false }));
    await user.click(screen.getByRole("button", { name: "Enable OIDC client" }));
    await user.click(await screen.findByRole("button", { name: "Enable" }));
    await waitFor(() =>
      expect(h.saveOidc).toHaveBeenCalledWith(expect.objectContaining({ isActive: true })),
    );
  });

  it("shows an error toast when the status change fails", async () => {
    h.saveOidc.mockResolvedValueOnce({ isSuccess: false, error: "save failed" });
    const user = userEvent.setup();
    renderCard();
    await user.click(screen.getByRole("button", { name: "Disable OIDC client" }));
    await user.click(await screen.findByRole("button", { name: "Disable" }));
    await waitFor(() => expect(h.showErrorToast).toHaveBeenCalledWith({ errors: "save failed" }));
  });

  it("does not render a per-row Template action", () => {
    renderCard();
    expect(screen.queryByRole("button", { name: "Template" })).toBeNull();
  });

  it("rotates the client secret and shows the new secret dialog", async () => {
    h.rotateSecret.mockResolvedValueOnce({ isSuccess: true, clientSecret: "new-secret-value" });
    const user = userEvent.setup();
    renderCard();
    await user.click(screen.getByRole("button", { name: "Rotate client secret" }));
    await user.click(await screen.findByRole("button", { name: "Rotate Secret" }));
    await waitFor(() => expect(h.rotateSecret).toHaveBeenCalled());
    expect(await screen.findByText("new-secret-value")).toBeTruthy();
    expect(h.showSuccessToast).toHaveBeenCalled();
  });

  it.each([
    ["public", { clientType: "public" }],
    ["public in another case", { clientType: "Public" }],
    // What `blocks new web` creates: the form shows it as a Web application.
    ["public with tokens in cookies", { clientType: "public", useTokensCookie: true }],
    ["device-flow", { isDeviceFlowClient: true }],
  ])("offers no rotate for a %s client, only the other actions", (_name, stored) => {
    renderCard(makeItem(stored));
    expect(screen.queryByRole("button", { name: "Rotate client secret" })).toBeNull();
    expect(screen.getByRole("button", { name: "edit-oidc" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "Disable OIDC client" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "Delete" })).toBeTruthy();
  });

  it.each([
    ["confidential", { clientType: "confidential" }],
    ["untyped", { clientType: null }],
  ])("offers rotate for a %s client", (_name, stored) => {
    renderCard(makeItem(stored));
    expect(screen.getByRole("button", { name: "Rotate client secret" })).toBeTruthy();
  });

  it("shows an error toast when rotation fails", async () => {
    h.rotateSecret.mockResolvedValueOnce({ isSuccess: false, errors: "rotate failed" });
    const user = userEvent.setup();
    renderCard();
    await user.click(screen.getByRole("button", { name: "Rotate client secret" }));
    await user.click(await screen.findByRole("button", { name: "Rotate Secret" }));
    await waitFor(() => expect(h.showErrorToast).toHaveBeenCalledWith({ errors: "rotate failed" }));
  });

  it("deletes the client after confirmation", async () => {
    h.deleteOidc.mockResolvedValueOnce({ isSuccess: true });
    const user = userEvent.setup();
    renderCard();
    await user.click(screen.getByRole("button", { name: "Delete" }));
    // the row trigger and the dialog confirm both read "Delete"; the confirm is the last one
    const buttons = await screen.findAllByRole("button", { name: "Delete" });
    await user.click(buttons[buttons.length - 1]);
    await waitFor(() =>
      expect(h.deleteOidc).toHaveBeenCalledWith({ itemId: "oidc-123", projectKey: "t1" }),
    );
    expect(h.showSuccessToast).toHaveBeenCalled();
  });

  it("shows an error toast when deletion returns a failure", async () => {
    h.deleteOidc.mockResolvedValueOnce({ isSuccess: false, error: "del failed" });
    const user = userEvent.setup();
    renderCard();
    await user.click(screen.getByRole("button", { name: "Delete" }));
    const buttons = await screen.findAllByRole("button", { name: "Delete" });
    await user.click(buttons[buttons.length - 1]);
    await waitFor(() => expect(h.showErrorToast).toHaveBeenCalledWith({ errors: "del failed" }));
  });

  describe("sign-in summary", () => {
    const policy = (
      method: IOidcClientLoginPolicy["method"],
      providers: IOidcClientLoginPolicy["providers"] = "default",
      selectedProviderIds: string[] = [],
    ): IOidcClientLoginPolicy => ({ method, providers, selectedProviderIds });

    it("says Follow project when the list has no policy for the client", () => {
      renderCard();
      expect(screen.getByText("Sign-in: Follow project")).toBeTruthy();
    });

    it.each([
      ["default", policy("default"), "Sign-in: Password + Social"],
      ["password", policy("password"), "Sign-in: Password only"],
      ["social", policy("social"), "Sign-in: Social only"],
      [
        "default with selected providers",
        policy("default", "selected", ["a", "b"]),
        "Sign-in: Password + Social (2 providers)",
      ],
      [
        "social with one selected provider",
        policy("social", "selected", ["a"]),
        "Sign-in: Social only (1 provider)",
      ],
    ])("shows the %s summary", (_name, value, text) => {
      renderCard(makeItem(), value);
      expect(screen.getByText(text)).toBeTruthy();
    });

    it("ignores stored providers when the method is Password only", () => {
      renderCard(makeItem(), policy("password", "selected", ["a"]));
      expect(screen.getByText("Sign-in: Password only")).toBeTruthy();
    });

    it("shows no summary for a device-flow client", () => {
      renderCard(makeItem({ isDeviceFlowClient: true }), policy("password"));
      expect(screen.queryByText(/^Sign-in:/)).toBeNull();
    });

    it("never sends loginPolicy when the active toggle is saved", async () => {
      h.saveOidc.mockResolvedValueOnce({ isSuccess: true });
      const user = userEvent.setup();
      renderCard(makeItem(), policy("social"));
      await user.click(screen.getByRole("button", { name: "Disable OIDC client" }));
      await user.click(await screen.findByRole("button", { name: "Disable" }));
      await waitFor(() => expect(h.saveOidc).toHaveBeenCalledTimes(1));
      expect(h.saveOidc.mock.calls[0][0]).not.toHaveProperty("loginPolicy");
    });
  });
});

describe("OIDCCard access (SPEC37 H13)", () => {
  const renderAs = (grants: string[]) =>
    render(
      <WithGrants grants={grants}>
        <table>
          <tbody>
            <OIDCCard oidc={makeItem() as never} />
          </tbody>
        </table>
      </WithGrants>,
    );

  it("a member with view only gets no row action", () => {
    renderAs(["oidc::view"]);
    expect(screen.queryByRole("button", { name: "Delete" })).toBeNull();
    expect(screen.queryByRole("button", { name: /Disable/ })).toBeNull();
  });

  it("manage brings the row actions", () => {
    renderAs(["oidc::view", "oidc::manage"]);
    expect(screen.getByRole("button", { name: "Delete" })).toBeTruthy();
  });
});
