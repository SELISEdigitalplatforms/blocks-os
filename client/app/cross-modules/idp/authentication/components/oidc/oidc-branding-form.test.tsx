import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { NuqsTestingAdapter, type OnUrlUpdateFunction } from "nuqs/adapters/testing";
import { beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({
  setActions: vi.fn(),
  useGetOidcTemplate: vi.fn(),
  saveTemplate: vi.fn(),
  getPresignedUrl: vi.fn(),
  uploadFile: vi.fn(),
  completeUpload: vi.fn(),
  uploadToSftp: vi.fn(),
  getFileByFileId: vi.fn(),
  showErrorToast: vi.fn(),
  showSuccessToast: vi.fn(),
  authConfig: undefined as unknown,
}));

vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  useProjectStore: () => ({ selectedProject: { tenantId: "t1" } }),
}));
vi.mock("@blocks-idp/authentication/contexts/oidc-branding-header-context", () => ({
  useOidcBrandingHeader: () => ({ setActions: h.setActions }),
}));
vi.mock("@blocks-idp/authentication/hooks/use-oidc-template", () => ({
  useGetOidcTemplate: h.useGetOidcTemplate,
  useSaveOidcTemplate: () => ({ mutateAsync: h.saveTemplate, isPending: false }),
}));
vi.mock("@blocks-idp/authentication/hooks/use-auth-config", () => ({
  useGetAuthConfig: () => ({ data: h.authConfig }),
}));
vi.mock("@blocks-storage/hooks/use-storage-file", () => ({
  useGetPreSignedUrlForUpload: () => ({ mutateAsync: h.getPresignedUrl }),
  useUploadFile: () => ({ mutateAsync: h.uploadFile }),
  useCompleteUpload: () => ({ mutateAsync: h.completeUpload }),
}));
vi.mock("@blocks-storage/services/storage.service", () => ({
  storageService: {
    file: { getFileByFileId: h.getFileByFileId },
    uploadPublicFileToSftp: h.uploadToSftp,
  },
}));
vi.mock("@/hooks/use-toast", () => ({
  showErrorToast: h.showErrorToast,
  showSuccessToast: h.showSuccessToast,
}));
vi.mock("./oidc-template-preview", () => ({
  OidcTemplatePreview: (props: {
    template: {
      branding: { brandName: string; logoUrlLight: string | null; logoUrlDark: string | null };
      theme: { light: { primary: string }; dark: { primary: string } };
      pages: Record<string, Record<string, string | null>>;
    };
    selectedPage: string;
    previewMode: string;
    showAuto: boolean;
    onPreviewModeChange: (mode: "light" | "dark" | "system") => void;
  }) => (
    <div
      data-testid="preview"
      data-page={props.selectedPage}
      data-mode={props.previewMode}
      data-show-auto={props.showAuto}
      data-light-primary={props.template.theme.light.primary}
      data-dark-primary={props.template.theme.dark.primary}
      data-logo-light={props.template.branding.logoUrlLight}
      data-logo-dark={props.template.branding.logoUrlDark}
    >
      <span>{props.template.branding.brandName}</span>
      <span>{props.template.pages[props.selectedPage].heading}</span>
      <span data-testid="preview-template">{JSON.stringify(props.template)}</span>
      <button type="button" onClick={() => props.onPreviewModeChange("light")}>
        Preview Light
      </button>
      <button type="button" onClick={() => props.onPreviewModeChange("dark")}>
        Preview Dark
      </button>
      <button type="button" onClick={() => props.onPreviewModeChange("system")}>
        Preview Auto
      </button>
    </div>
  ),
}));

import { OidcBrandingForm } from "./oidc-branding-form";
import { WithGrants } from "@/test-utils/test-providers/feature-access";
import { DEFAULT_OIDC_UI_TEMPLATE } from "./oidc-template-defaults";
import { validateOidcUiTemplate } from "./oidc-template-validation";

type HeaderActions = {
  onSave: () => Promise<void>;
  onUndo: () => void;
  isBusy: boolean;
  isDirty: boolean;
  isValid: boolean;
};

const latestActions = () => {
  const calls = h.setActions.mock.calls.filter((call) => call[0] !== null);
  return calls.at(-1)?.[0] as HeaderActions;
};

const renderOidcForm = (searchParams = "", onUrlUpdate?: OnUrlUpdateFunction) =>
  render(
    <NuqsTestingAdapter hasMemory searchParams={searchParams} onUrlUpdate={onUrlUpdate}>
      <OidcBrandingForm />
    </NuqsTestingAdapter>,
  );

const renderForm = async (searchParams = "", onUrlUpdate?: OnUrlUpdateFunction) => {
  renderOidcForm(searchParams, onUrlUpdate);
  await screen.findByRole("tab", { name: "Branding" });
  await waitFor(() => expect(latestActions()).toBeTruthy());
};

beforeEach(() => {
  vi.clearAllMocks();
  h.useGetOidcTemplate.mockReturnValue({
    data: structuredClone(DEFAULT_OIDC_UI_TEMPLATE),
    isLoading: false,
    isError: false,
  });
  h.saveTemplate.mockResolvedValue({ isSuccess: true, itemId: "template-1" });
  globalThis.URL.createObjectURL = vi.fn(() => "blob:preview");
  globalThis.URL.revokeObjectURL = vi.fn();
});

// The live preview re-renders on every draft keystroke. Under a busy jsdom
// worker that exceeds the default 5s budget even though the same cases pass
// in isolation in ~2s.
describe("OidcBrandingForm", { timeout: 15_000 }, () => {
  it("preserves the loading and GET-unavailable states", () => {
    h.useGetOidcTemplate.mockReturnValue({ data: undefined, isLoading: true, isError: false });
    const { container, unmount } = renderOidcForm();
    expect(container.querySelectorAll('[class*="animate-pulse"]').length).toBeGreaterThan(0);

    unmount();
    h.useGetOidcTemplate.mockReturnValue({ data: undefined, isLoading: false, isError: true });
    renderOidcForm();
    expect(screen.getByRole("alert").textContent).toContain("Unable to load the OIDC template");
  });

  it("shows Branding, Theme, and Pages with Branding selected initially", async () => {
    await renderForm();
    expect(screen.getByRole("tab", { name: "Branding" }).getAttribute("aria-selected")).toBe(
      "true",
    );
    expect(screen.getByRole("tab", { name: "Theme" })).toBeTruthy();
    expect(screen.getByRole("tab", { name: "Pages" })).toBeTruthy();
    expect(latestActions().isDirty).toBe(false);
    expect(latestActions().isValid).toBe(true);
  });

  it("gives the live preview enough room to avoid a congested page layout", async () => {
    await renderForm("?section=pages");
    const previewFrame = screen.getByTestId("preview").parentElement;

    expect(previewFrame?.className).toContain("max-w-2xl");
    expect(previewFrame?.parentElement?.className).toContain("min-h-[500px]");
    expect(previewFrame?.parentElement?.className).toContain("lg:min-h-[620px]");
  });

  it("restores the editor context from the URL and persists subsequent tab choices", async () => {
    const onUrlUpdate = vi.fn<OnUrlUpdateFunction>();
    const user = userEvent.setup();
    await renderForm("?section=theme&palette=dark&preview=dark&page=signup", onUrlUpdate);

    expect(screen.getByRole("tab", { name: "Theme" }).getAttribute("aria-selected")).toBe("true");
    expect(screen.getByRole("tab", { name: "Dark" }).getAttribute("aria-selected")).toBe("true");
    expect(screen.getByLabelText("Dark Primary")).toBeTruthy();

    await user.click(screen.getByRole("tab", { name: "Pages" }));
    expect(screen.getByRole("tab", { name: "Signup" }).getAttribute("aria-selected")).toBe("true");
    await user.click(screen.getByRole("tab", { name: "Account Selector" }));

    await waitFor(() => expect(onUrlUpdate).toHaveBeenCalled());
    const latestUpdate = onUrlUpdate.mock.calls.at(-1)?.[0];
    expect(latestUpdate?.searchParams.get("section")).toBe("pages");
    expect(latestUpdate?.searchParams.get("page")).toBe("accountSelector");
  });

  it("shows the compiled-in constants when GET succeeds with a null template", async () => {
    h.useGetOidcTemplate.mockReturnValue({ data: null, isLoading: false, isError: false });
    const user = userEvent.setup();
    await renderForm();

    expect(screen.getByLabelText(/Brand name/)).toHaveProperty(
      "value",
      DEFAULT_OIDC_UI_TEMPLATE.branding.brandName,
    );
    await user.click(screen.getByRole("tab", { name: "Theme" }));
    expect(screen.getByLabelText("Light Primary")).toHaveProperty(
      "value",
      DEFAULT_OIDC_UI_TEMPLATE.theme.light.primary,
    );
    await user.click(screen.getByRole("tab", { name: "Pages" }));
    expect(screen.getByLabelText(/Heading/)).toHaveProperty(
      "value",
      DEFAULT_OIDC_UI_TEMPLATE.pages.signup.heading,
    );
    expect(latestActions().isDirty).toBe(false);
    expect(latestActions().isValid).toBe(true);
  });

  it("falls back only for genuinely absent fields", async () => {
    const partial = structuredClone(DEFAULT_OIDC_UI_TEMPLATE) as unknown as Record<
      string,
      Record<string, unknown>
    >;
    delete (partial.theme.light as Record<string, unknown>).secondary;
    delete (
      (partial.pages as Record<string, Record<string, unknown>>).signup as Record<string, unknown>
    ).submitButton;
    h.useGetOidcTemplate.mockReturnValue({ data: partial, isLoading: false, isError: false });
    const user = userEvent.setup();
    await renderForm();

    await user.click(screen.getByRole("tab", { name: "Theme" }));
    expect(screen.getByLabelText("Light Secondary")).toHaveProperty(
      "value",
      DEFAULT_OIDC_UI_TEMPLATE.theme.light.secondary,
    );
    await user.click(screen.getByRole("tab", { name: "Pages" }));
    await user.click(screen.getByRole("tab", { name: "Signup" }));
    expect(screen.getByTestId("preview").getAttribute("data-page")).toBe("signup");
    expect(screen.getByLabelText(/Submit button/)).toHaveProperty(
      "value",
      DEFAULT_OIDC_UI_TEMPLATE.pages.signup.submitButton,
    );
  });

  it("C8: a pre-Phase-1 response with no logoUrlLight/logoUrlDark/buttonText keys still loads", async () => {
    const legacy = structuredClone(DEFAULT_OIDC_UI_TEMPLATE) as unknown as Record<
      string,
      Record<string, unknown>
    >;
    delete legacy.branding.logoUrlLight;
    delete legacy.branding.logoUrlDark;
    delete (legacy.theme as Record<string, Record<string, unknown>>).light.buttonText;
    delete (legacy.theme as Record<string, Record<string, unknown>>).dark.buttonText;
    h.useGetOidcTemplate.mockReturnValue({ data: legacy, isLoading: false, isError: false });
    const user = userEvent.setup();
    await renderForm();

    expect(screen.getByTestId("preview").getAttribute("data-logo-light")).toBeNull();
    expect(screen.getByTestId("preview").getAttribute("data-logo-dark")).toBeNull();
    await user.click(screen.getByRole("tab", { name: "Theme" }));
    expect(screen.getByLabelText("Light Button text")).toHaveProperty(
      "value",
      DEFAULT_OIDC_UI_TEMPLATE.theme.light.buttonText,
    );
    expect(latestActions().isValid).toBe(true);
  });

  it("lists all seven pages, shows only the selected page fields, and always shows Footer", async () => {
    const user = userEvent.setup();
    await renderForm();
    await user.click(screen.getByRole("tab", { name: "Pages" }));

    for (const name of [
      "Login",
      "Signup",
      "Forgot Password",
      "Reset Password",
      "Activation",
      "MFA",
      "Account Selector",
    ]) {
      expect(screen.getByRole("tab", { name })).toBeTruthy();
    }
    expect(screen.getByTestId("preview").getAttribute("data-page")).toBe("signup");
    expect(screen.getByLabelText(/First name label/)).toBeTruthy();
    expect(screen.queryByLabelText(/Activation error title/)).toBeNull();
    expect(screen.getByLabelText(/Footer/)).toBeTruthy();

    await user.click(screen.getByRole("tab", { name: "Login" }));
    expect(screen.getByLabelText(/Activation error title/)).toBeTruthy();
    expect(screen.queryByLabelText(/First name label/)).toBeNull();
    expect(screen.getByLabelText(/Footer/)).toBeTruthy();
    expect(screen.getByTestId("preview").getAttribute("data-page")).toBe("login");
  });

  it("updates page previews live and retains unsaved copy while switching pages", async () => {
    const user = userEvent.setup();
    await renderForm();
    await user.click(screen.getByRole("tab", { name: "Pages" }));
    const heading = screen.getByLabelText(/Heading/);
    await user.clear(heading);
    await user.type(heading, "Unsaved signup heading");
    expect(screen.getByText("Unsaved signup heading")).toBeTruthy();

    await user.click(screen.getByRole("tab", { name: "Login" }));
    await user.click(screen.getByRole("tab", { name: "Signup" }));
    expect(screen.getByLabelText(/Heading/)).toHaveProperty("value", "Unsaved signup heading");
  });

  it("keeps the Theme sub-switcher and preview mode synchronized in both directions", async () => {
    const user = userEvent.setup();
    await renderForm();
    await user.click(screen.getByRole("tab", { name: "Theme" }));
    expect(screen.getByTestId("preview").getAttribute("data-mode")).toBe("light");
    expect(screen.getByTestId("preview").getAttribute("data-show-auto")).toBe("false");

    await user.click(screen.getByRole("tab", { name: "Dark" }));
    expect(screen.getByLabelText("Dark Primary")).toBeTruthy();
    expect(screen.getByTestId("preview").getAttribute("data-mode")).toBe("dark");

    await user.click(screen.getByRole("button", { name: "Preview Light" }));
    expect(screen.getByLabelText("Light Primary")).toBeTruthy();
    expect(screen.getByTestId("preview").getAttribute("data-mode")).toBe("light");
  });

  it("keeps palette edits independent and retains them across palette switches", async () => {
    const user = userEvent.setup();
    await renderForm();
    await user.click(screen.getByRole("tab", { name: "Theme" }));
    await user.click(screen.getByRole("tab", { name: "Dark" }));
    const darkDanger = screen.getByLabelText("Dark Danger");
    await user.clear(darkDanger);
    await user.type(darkDanger, "#123456");
    expect(screen.getByTestId("preview-template").textContent).toContain('"danger":"#123456"');

    await user.click(screen.getByRole("tab", { name: "Light" }));
    expect(screen.getByLabelText("Light Danger")).toHaveProperty(
      "value",
      DEFAULT_OIDC_UI_TEMPLATE.theme.light.danger,
    );
    await user.click(screen.getByRole("tab", { name: "Dark" }));
    expect(screen.getByLabelText("Dark Danger")).toHaveProperty("value", "#123456");
  });

  it("H5/C6: validates the new Button text field like every other palette color", async () => {
    const user = userEvent.setup();
    await renderForm();
    await user.click(screen.getByRole("tab", { name: "Theme" }));
    expect(screen.getByLabelText("Light Button text")).toHaveProperty(
      "value",
      DEFAULT_OIDC_UI_TEMPLATE.theme.light.buttonText,
    );

    const buttonText = screen.getByLabelText("Light Button text");
    await user.clear(buttonText);
    expect(
      screen.getByText("Light Button text must be a valid hex color (#RGB or #RRGGBB)"),
    ).toBeTruthy();
    expect(latestActions().isValid).toBe(false);

    await user.type(buttonText, "#0c1024");
    expect(latestActions().isValid).toBe(true);
    expect(screen.getByTestId("preview-template").textContent).toContain('"buttonText":"#0c1024"');
  });

  it("sends one complete current template and establishes a new saved baseline", async () => {
    const user = userEvent.setup();
    await renderForm();
    await user.clear(screen.getByLabelText(/Brand name/));
    await user.type(screen.getByLabelText(/Brand name/), "Acme Corp");

    await user.click(screen.getByRole("tab", { name: "Theme" }));
    await user.click(screen.getByRole("tab", { name: "Dark" }));
    await user.clear(screen.getByLabelText("Dark Primary"));
    await user.type(screen.getByLabelText("Dark Primary"), "#112233");

    await user.click(screen.getByRole("tab", { name: "Pages" }));
    await user.click(screen.getByRole("tab", { name: "Signup" }));
    await user.clear(screen.getByLabelText(/Heading/));
    await user.type(screen.getByLabelText(/Heading/), "Join Acme");
    fireEvent.change(screen.getByLabelText(/Footer/), { target: { value: "Acme {year}" } });

    await act(async () => latestActions().onSave());

    expect(h.saveTemplate).toHaveBeenCalledTimes(1);
    const payload = h.saveTemplate.mock.calls[0][0];
    expect(payload).toEqual({
      ...DEFAULT_OIDC_UI_TEMPLATE,
      branding: { brandName: "Acme Corp", logoUrlLight: null, logoUrlDark: null },
      theme: {
        light: DEFAULT_OIDC_UI_TEMPLATE.theme.light,
        dark: { ...DEFAULT_OIDC_UI_TEMPLATE.theme.dark, primary: "#112233" },
      },
      pages: {
        ...DEFAULT_OIDC_UI_TEMPLATE.pages,
        signup: { ...DEFAULT_OIDC_UI_TEMPLATE.pages.signup, heading: "Join Acme" },
        shared: { ...DEFAULT_OIDC_UI_TEMPLATE.pages.shared, footerText: "Acme {year}" },
      },
    });
    expect(Object.keys(payload.theme.light)).toHaveLength(12);
    expect(Object.keys(payload.theme.dark)).toHaveLength(12);
    // #414: emailFirst is the ninth key (7 pages + shared, now 8 + shared).
    expect(Object.keys(payload.pages)).toHaveLength(9);
    expect(h.showSuccessToast).toHaveBeenCalledWith({
      description: "Template saved successfully",
    });
    await waitFor(() => expect(latestActions().isDirty).toBe(false));
  });

  it("blocks Save with exact inline errors for required page copy and palette colors", async () => {
    const user = userEvent.setup();
    await renderForm();
    await user.click(screen.getByRole("tab", { name: "Theme" }));
    await user.click(screen.getByRole("tab", { name: "Dark" }));
    await user.clear(screen.getByLabelText("Dark Border"));
    expect(
      screen.getByText(
        "Dark Border must be a valid hex color (#RGB or #RRGGBB) or rgba(r,g,b,a) color",
      ),
    ).toBeTruthy();
    expect(latestActions().isValid).toBe(false);
    await act(async () => latestActions().onSave());
    expect(h.saveTemplate).not.toHaveBeenCalled();

    await user.type(screen.getByLabelText("Dark Border"), "#123");
    await user.click(screen.getByRole("tab", { name: "Pages" }));
    await user.clear(screen.getByLabelText(/Heading/));
    expect(screen.getByText("Heading must be between 1 and 200 characters")).toBeTruthy();
    expect(latestActions().isValid).toBe(false);
  });

  it("saves cleared optional page fields as null", async () => {
    const user = userEvent.setup();
    await renderForm();
    await user.click(screen.getByRole("tab", { name: "Pages" }));
    await user.click(screen.getByRole("tab", { name: "MFA" }));
    await user.clear(screen.getByLabelText("Resend button"));
    await user.click(screen.getByRole("tab", { name: "Account Selector" }));
    await user.clear(screen.getByLabelText("Subheading"));

    await act(async () => latestActions().onSave());
    const payload = h.saveTemplate.mock.calls[0][0];
    expect(payload.pages.mfa.resendButton).toBeNull();
    expect(payload.pages.accountSelector.subheading).toBeNull();
  });

  it("requires the SSO separator, so the editor never sends a save blocks-iam would refuse", async () => {
    const user = userEvent.setup();
    await renderForm();
    await user.click(screen.getByRole("tab", { name: "Pages" }));

    const separator = screen.getByLabelText(/SSO separator/);
    // No grey "or" hint: on an empty required field it read as a filled-in value.
    expect(separator.getAttribute("placeholder")).toBeNull();
    expect(separator.closest("div")?.textContent).toContain("*");

    await user.clear(separator);
    expect(screen.getByText("SSO separator must be between 1 and 200 characters")).toBeTruthy();
    expect(latestActions().isValid).toBe(false);
    expect(screen.getByRole("button", { name: "Save Signup page" })).toHaveProperty(
      "disabled",
      true,
    );
    await act(async () => latestActions().onSave());
    expect(h.saveTemplate).not.toHaveBeenCalled();

    await user.type(separator, " ");
    expect(latestActions().isValid).toBe(false);

    await user.clear(separator);
    await user.type(separator, "or");
    expect(latestActions().isValid).toBe(true);
    await act(async () => latestActions().onSave());
    expect(h.saveTemplate.mock.calls[0][0].pages.signup.ssoSeparatorText).toBe("or");
  });

  describe("per-page Save", () => {
    it("saves only the edited page (and shared footer), leaving another page's pending edit unsaved", async () => {
      const user = userEvent.setup();
      await renderForm();
      await user.click(screen.getByRole("tab", { name: "Pages" }));
      await user.click(screen.getByRole("tab", { name: "Signup" }));
      await user.clear(screen.getByLabelText(/Heading/));
      await user.type(screen.getByLabelText(/Heading/), "Join Acme");
      fireEvent.change(screen.getByLabelText(/Footer/), { target: { value: "Acme {year}" } });

      // A pending edit on a different page that hasn't been saved yet.
      await user.click(screen.getByRole("tab", { name: "Login" }));
      await user.clear(screen.getByLabelText(/Heading/));
      await user.type(screen.getByLabelText(/Heading/), "Unsaved login heading");

      await user.click(screen.getByRole("tab", { name: "Signup" }));
      await user.click(screen.getByRole("button", { name: "Save Signup page" }));

      await waitFor(() => expect(h.saveTemplate).toHaveBeenCalledTimes(1));
      const payload = h.saveTemplate.mock.calls[0][0];
      expect(payload.pages.signup.heading).toBe("Join Acme");
      expect(payload.pages.shared.footerText).toBe("Acme {year}");
      // Login's pending edit was not part of this save.
      expect(payload.pages.login.heading).toBe(DEFAULT_OIDC_UI_TEMPLATE.pages.login.heading);
      expect(h.showSuccessToast).toHaveBeenCalledWith({
        description: "Signup page saved successfully",
      });

      // The unsaved Login edit is still sitting in the draft, untouched.
      await user.click(screen.getByRole("tab", { name: "Login" }));
      expect(screen.getByLabelText(/Heading/)).toHaveProperty("value", "Unsaved login heading");
    });

    it("keeps one stable button label across pages while naming the page for screen readers", async () => {
      const user = userEvent.setup();
      await renderForm();
      await user.click(screen.getByRole("tab", { name: "Pages" }));
      expect(screen.getByRole("button", { name: "Save Signup page" }).textContent).toBe(
        "Save changes",
      );

      // The longest page name would otherwise stretch the button on every switch.
      await user.click(screen.getByRole("tab", { name: "Account Selector" }));
      expect(screen.getByRole("button", { name: "Save Account Selector page" }).textContent).toBe(
        "Save changes",
      );
    });

    it("disables Save page until that page (or shared) actually changes, and re-disables after saving", async () => {
      const user = userEvent.setup();
      await renderForm();
      await user.click(screen.getByRole("tab", { name: "Pages" }));
      const saveSignup = screen.getByRole("button", { name: "Save Signup page" });
      expect(saveSignup).toHaveProperty("disabled", true);

      await user.type(screen.getByLabelText(/Heading/), " updated");
      expect(saveSignup).toHaveProperty("disabled", false);

      await user.click(saveSignup);
      await waitFor(() =>
        expect(screen.getByRole("button", { name: "Save Signup page" })).toHaveProperty(
          "disabled",
          true,
        ),
      );
    });

    it("stays enabled and savable even while an unrelated Theme field is currently invalid", async () => {
      const user = userEvent.setup();
      await renderForm();
      await user.click(screen.getByRole("tab", { name: "Theme" }));
      await user.click(screen.getByRole("tab", { name: "Dark" }));
      await user.clear(screen.getByLabelText("Dark Border"));
      expect(latestActions().isValid).toBe(false);

      await user.click(screen.getByRole("tab", { name: "Pages" }));
      await user.type(screen.getByLabelText(/Heading/), " updated");
      const saveSignup = screen.getByRole("button", { name: "Save Signup page" });
      expect(saveSignup).toHaveProperty("disabled", false);

      await user.click(saveSignup);
      await waitFor(() => expect(h.saveTemplate).toHaveBeenCalledTimes(1));
      // The broken Dark Border never reached the server - it came from savedTemplate.
      expect(h.saveTemplate.mock.calls[0][0].theme.dark.border).toBe(
        DEFAULT_OIDC_UI_TEMPLATE.theme.dark.border,
      );
    });

    it("blocks Save page while that page's own field is invalid", async () => {
      const user = userEvent.setup();
      await renderForm();
      await user.click(screen.getByRole("tab", { name: "Pages" }));
      await user.clear(screen.getByLabelText(/Heading/));
      expect(screen.getByRole("button", { name: "Save Signup page" })).toHaveProperty(
        "disabled",
        true,
      );
      expect(h.saveTemplate).not.toHaveBeenCalled();
    });

    it("shows server errors from a failed page save without discarding the pending edit", async () => {
      h.saveTemplate.mockResolvedValue({
        isSuccess: false,
        errors: { "Pages.Signup.Heading": "server signup error" },
      });
      const user = userEvent.setup();
      await renderForm();
      await user.click(screen.getByRole("tab", { name: "Pages" }));
      await user.type(screen.getByLabelText(/Heading/), " updated");
      await user.click(screen.getByRole("button", { name: "Save Signup page" }));

      expect(await screen.findByText("Heading server signup error")).toBeTruthy();
      expect(h.showSuccessToast).not.toHaveBeenCalled();
      expect(screen.getByLabelText(/Heading/)).toHaveProperty(
        "value",
        `${DEFAULT_OIDC_UI_TEMPLATE.pages.signup.heading} updated`,
      );
    });

    it("names the page and field of every server error in the toast, not just the message", async () => {
      h.saveTemplate.mockResolvedValue({
        isSuccess: false,
        errors: {
          "Pages.Activation.InvalidMessage": "must be between 1 and 500 characters",
          "Pages.Signup.Heading": "server signup error",
        },
      });
      const user = userEvent.setup();
      await renderForm();
      await user.click(screen.getByRole("tab", { name: "Pages" }));
      await user.type(screen.getByLabelText(/Heading/), " updated");
      await user.click(screen.getByRole("button", { name: "Save Signup page" }));

      await waitFor(() =>
        expect(h.showErrorToast).toHaveBeenCalledWith({
          errors: {
            "Pages.Activation.InvalidMessage":
              "Activation · Invalid link message: must be between 1 and 500 characters",
            "Pages.Signup.Heading": "Signup · Heading: server signup error",
          },
        }),
      );
      // The error beside the field keeps its short, in-place form.
      expect(screen.getByText("Heading server signup error")).toBeTruthy();
    });
  });

  describe("a template saved before blocks-iam added its newer fields", () => {
    // What the management GET serves for one today: every later field arrives as null.
    const legacyTemplate = () => {
      const template = structuredClone(DEFAULT_OIDC_UI_TEMPLATE) as unknown as {
        pages: Record<string, Record<string, unknown>>;
      };
      template.pages.login.ssoSeparatorText = null;
      template.pages.signup.ssoSeparatorText = null;
      template.pages.signup.emailSentSubtitle = null;
      template.pages.forgotPassword.introText = null;
      template.pages.resetPassword.missingCodeMessage = null;
      template.pages.activation.invalidMessage = null;
      template.pages.accountSelector.bodyText = null;
      template.pages.shared.helpPrompt = null;
      template.pages.shared.supportLinkText = null;
      return template;
    };

    beforeEach(() => {
      h.useGetOidcTemplate.mockReturnValue({
        data: legacyTemplate(),
        isLoading: false,
        isError: false,
      });
    });

    it("loads complete and valid, with nothing marked unsaved", async () => {
      await renderForm();
      expect(latestActions().isValid).toBe(true);
      expect(latestActions().isDirty).toBe(false);
    });

    it("saves a single page with a complete template, leaving blocks-iam nothing to reject", async () => {
      const user = userEvent.setup();
      await renderForm();
      await user.click(screen.getByRole("tab", { name: "Pages" }));
      await user.click(screen.getByRole("tab", { name: "Login" }));
      await user.type(screen.getByLabelText(/Heading/), " today");
      await user.click(screen.getByRole("button", { name: "Save Login page" }));

      await waitFor(() => expect(h.saveTemplate).toHaveBeenCalledTimes(1));
      const payload = h.saveTemplate.mock.calls[0][0];
      expect(validateOidcUiTemplate(payload)).toEqual({});
      expect(payload.pages.login.ssoSeparatorText).toBe("or");
      expect(payload.pages.signup.emailSentSubtitle).toBe(
        DEFAULT_OIDC_UI_TEMPLATE.pages.signup.emailSentSubtitle,
      );
      expect(payload.pages.shared.helpPrompt).toBe(
        DEFAULT_OIDC_UI_TEMPLATE.pages.shared.helpPrompt,
      );
    });
  });

  it("takes the tenant's own Terms and Privacy link targets and blocks non-URLs", async () => {
    const user = userEvent.setup();
    await renderForm();
    await user.click(screen.getByRole("tab", { name: "Pages" }));

    const termsUrl = screen.getByLabelText("Terms link URL");
    const privacyUrl = screen.getByLabelText("Privacy link URL");
    expect(termsUrl).toHaveProperty("value", DEFAULT_OIDC_UI_TEMPLATE.pages.signup.termsLinkUrl);

    await user.clear(termsUrl);
    await user.type(termsUrl, "not-a-url");
    expect(screen.getByText("Terms link URL must be an absolute http or https URL")).toBeTruthy();
    expect(latestActions().isValid).toBe(false);

    await user.clear(termsUrl);
    await user.type(termsUrl, "https://acme.example/terms");
    await user.clear(privacyUrl);
    await user.type(privacyUrl, "https://acme.example/privacy");
    expect(latestActions().isValid).toBe(true);

    await act(async () => latestActions().onSave());
    const payload = h.saveTemplate.mock.calls[0][0];
    expect(payload.pages.signup.termsLinkUrl).toBe("https://acme.example/terms");
    expect(payload.pages.signup.privacyLinkUrl).toBe("https://acme.example/privacy");
  });

  it("takes a web page or an email address as the support link and blocks anything else", async () => {
    const user = userEvent.setup();
    await renderForm();
    await user.click(screen.getByRole("tab", { name: "Pages" }));

    const supportLink = screen.getByLabelText("Support link");
    expect(supportLink).toHaveProperty("value", "");

    await user.type(supportLink, "acme support");
    expect(
      screen.getByText("Support link must be an http or https address, or an email address"),
    ).toBeTruthy();
    expect(latestActions().isValid).toBe(false);

    await user.clear(supportLink);
    await user.type(supportLink, "support@acme.example");
    expect(supportLink).toHaveProperty("value", "support@acme.example");
    expect(latestActions().isValid).toBe(true);
    await act(async () => latestActions().onSave());
    expect(h.saveTemplate.mock.calls[0][0].pages.shared.supportLinkUrl).toBe(
      "mailto:support@acme.example",
    );
    expect(supportLink).toHaveProperty("value", "support@acme.example");

    await user.clear(supportLink);
    await user.type(supportLink, "https://acme.example/support");
    await act(async () => latestActions().onSave());
    expect(h.saveTemplate.mock.calls[1][0].pages.shared.supportLinkUrl).toBe(
      "https://acme.example/support",
    );

    await user.clear(supportLink);
    await act(async () => latestActions().onSave());
    expect(h.saveTemplate.mock.calls[2][0].pages.shared.supportLinkUrl).toBeNull();
  });

  it("shows server field errors beside inputs without accepting the failed save", async () => {
    h.saveTemplate.mockResolvedValue({
      isSuccess: false,
      errors: {
        "Branding.BrandName": "server brand error",
        "Theme.Dark.Primary": "server dark error",
        "Pages.Signup.Heading": "server signup error",
      },
    });
    const user = userEvent.setup();
    await renderForm();
    await user.type(screen.getByLabelText(/Brand name/), " updated");
    await act(async () => latestActions().onSave());

    expect(screen.getByText("Brand name server brand error")).toBeTruthy();
    expect(h.showSuccessToast).not.toHaveBeenCalled();
    expect(latestActions().isDirty).toBe(true);

    await user.click(screen.getByRole("tab", { name: "Theme" }));
    await user.click(screen.getByRole("tab", { name: "Dark" }));
    expect(screen.getByText("Dark Primary server dark error")).toBeTruthy();
    await user.click(screen.getByRole("tab", { name: "Pages" }));
    await user.click(screen.getByRole("tab", { name: "Signup" }));
    expect(screen.getByText("Heading server signup error")).toBeTruthy();
  });

  it("Undo restores unsaved changes across Branding, Theme, and Pages", async () => {
    const user = userEvent.setup();
    await renderForm();
    await user.type(screen.getByLabelText(/Brand name/), " changed");
    await user.click(screen.getByRole("tab", { name: "Theme" }));
    await user.click(screen.getByRole("tab", { name: "Dark" }));
    await user.clear(screen.getByLabelText("Dark Primary"));
    await user.type(screen.getByLabelText("Dark Primary"), "#abcdef");
    await user.click(screen.getByRole("tab", { name: "Pages" }));
    await user.click(screen.getByRole("tab", { name: "Signup" }));
    await user.clear(screen.getByLabelText(/Heading/));
    await user.type(screen.getByLabelText(/Heading/), "Unsaved signup");
    expect(latestActions().isDirty).toBe(true);

    act(() => latestActions().onUndo());
    expect(screen.getByLabelText(/Heading/)).toHaveProperty(
      "value",
      DEFAULT_OIDC_UI_TEMPLATE.pages.signup.heading,
    );
    await user.click(screen.getByRole("tab", { name: "Theme" }));
    expect(screen.getByLabelText("Dark Primary")).toHaveProperty(
      "value",
      DEFAULT_OIDC_UI_TEMPLATE.theme.dark.primary,
    );
    await user.click(screen.getByRole("tab", { name: "Branding" }));
    expect(screen.getByLabelText(/Brand name/)).toHaveProperty(
      "value",
      DEFAULT_OIDC_UI_TEMPLATE.branding.brandName,
    );
    expect(latestActions().isDirty).toBe(false);
  });

  it("H1/H2: uploads a pending logo per slot independently and saves the resolved URLs", async () => {
    h.getPresignedUrl.mockResolvedValue({ isSuccess: true, uploadUrl: "u", fileId: "f1" });
    h.uploadFile.mockResolvedValue({});
    h.getFileByFileId
      .mockResolvedValueOnce({ url: "https://cdn.example.com/light.png" })
      .mockResolvedValueOnce({ url: "https://cdn.example.com/dark.png" });
    const user = userEvent.setup();
    await renderForm();

    await user.upload(
      document.getElementById("client-logo-upload-light") as HTMLInputElement,
      new File(["x"], "light.png", { type: "image/png" }),
    );
    expect(screen.getByTestId("preview").getAttribute("data-logo-light")).toBe("blob:preview");
    // Only the light slot was touched - the dark slot has nothing pending yet.
    expect(screen.getByTestId("preview").getAttribute("data-logo-dark")).toBeNull();

    await user.upload(
      document.getElementById("client-logo-upload-dark") as HTMLInputElement,
      new File(["x"], "dark.png", { type: "image/png" }),
    );
    expect(screen.getByTestId("preview").getAttribute("data-logo-dark")).toBe("blob:preview");

    await act(async () => latestActions().onSave());
    expect(h.uploadFile).toHaveBeenCalledTimes(2);
    expect(h.saveTemplate.mock.calls[0][0].branding.logoUrlLight).toBe(
      "https://cdn.example.com/light.png",
    );
    expect(h.saveTemplate.mock.calls[0][0].branding.logoUrlDark).toBe(
      "https://cdn.example.com/dark.png",
    );
  });

  it.each([true, false])(
    "uploads a logo through the server to SFTP storage (stored: %s)",
    async (stored) => {
      h.getPresignedUrl.mockResolvedValue({
        isSuccess: false,
        errors: { StorageStrategy: "pre_signed_upload_not_supported" },
      });
      h.uploadToSftp.mockResolvedValue({ isSuccess: stored, fileId: "sftp-1", errors: null });
      const url =
        "https://os.example.com/api/data/files/public-file?ConfigurationName=Default&signature=v2.x";
      h.getFileByFileId.mockResolvedValue({ url });
      const user = userEvent.setup();
      await renderForm();
      const logo = new File(["x"], "light.png", { type: "image/png" });
      await user.upload(
        document.getElementById("client-logo-upload-light") as HTMLInputElement,
        logo,
      );

      await act(async () => latestActions().onSave());

      expect(h.uploadToSftp).toHaveBeenCalledWith(logo, "t1");
      expect(h.uploadFile).not.toHaveBeenCalled();
      if (stored) {
        expect(h.getFileByFileId).toHaveBeenCalledWith({ itemId: "sftp-1", projectKey: "t1" });
        expect(h.saveTemplate.mock.calls[0][0].branding.logoUrlLight).toBe(url);
      } else {
        expect(h.saveTemplate).not.toHaveBeenCalled();
        expect(h.showErrorToast).toHaveBeenCalled();
      }
    },
  );

  it("H3: an only-light logo resolves for both preview modes until a dark logo is set", async () => {
    const withLogo = structuredClone(DEFAULT_OIDC_UI_TEMPLATE);
    withLogo.branding.logoUrlLight = "https://cdn.example.com/light-only.png";
    h.useGetOidcTemplate.mockReturnValue({ data: withLogo, isLoading: false, isError: false });
    await renderForm();

    expect(screen.getByTestId("preview").getAttribute("data-logo-light")).toBe(
      "https://cdn.example.com/light-only.png",
    );
    expect(screen.getByTestId("preview").getAttribute("data-logo-dark")).toBeNull();
  });

  it("C1/C3: removing one slot only clears that slot, leaving the other untouched", async () => {
    const withBoth = structuredClone(DEFAULT_OIDC_UI_TEMPLATE);
    withBoth.branding.logoUrlLight = "https://cdn.example.com/old-light.png";
    withBoth.branding.logoUrlDark = "https://cdn.example.com/old-dark.png";
    h.useGetOidcTemplate.mockReturnValue({ data: withBoth, isLoading: false, isError: false });
    const user = userEvent.setup();
    await renderForm();

    const removeButtons = screen.getAllByRole("button", { name: "Remove logo" });
    expect(removeButtons).toHaveLength(2);
    await user.click(removeButtons[0]);

    expect(screen.getByTestId("preview").getAttribute("data-logo-light")).toBeNull();
    expect(screen.getByTestId("preview").getAttribute("data-logo-dark")).toBe(
      "https://cdn.example.com/old-dark.png",
    );

    await act(async () => latestActions().onSave());
    expect(h.saveTemplate.mock.calls[0][0].branding.logoUrlLight).toBeNull();
    expect(h.saveTemplate.mock.calls[0][0].branding.logoUrlDark).toBe(
      "https://cdn.example.com/old-dark.png",
    );
  });

  it("C1: rejects invalid files at one slot without affecting the other slot's file", async () => {
    const user = userEvent.setup();
    await renderForm();

    await user.upload(
      document.getElementById("client-logo-upload-light") as HTMLInputElement,
      new File(["x"], "logo.png", { type: "image/png" }),
    );
    expect(screen.getByTestId("preview").getAttribute("data-logo-light")).toBe("blob:preview");

    const darkInput = document.getElementById("client-logo-upload-dark") as HTMLInputElement;
    Object.defineProperty(darkInput, "files", {
      value: [new File(["x"], "logo.txt", { type: "text/plain" })],
      configurable: true,
    });
    fireEvent.change(darkInput);
    expect(h.showErrorToast).toHaveBeenCalledWith({
      errors: "Only PNG, JPG, SVG, and WebP images are allowed",
    });
    // The light slot's already-selected file survives the dark slot's rejection.
    expect(screen.getByTestId("preview").getAttribute("data-logo-light")).toBe("blob:preview");
    expect(screen.getByTestId("preview").getAttribute("data-logo-dark")).toBeNull();

    Object.defineProperty(darkInput, "files", {
      value: [new File([new Uint8Array(3 * 1024 * 1024)], "logo.png", { type: "image/png" })],
      configurable: true,
    });
    fireEvent.change(darkInput);
    expect(h.showErrorToast).toHaveBeenCalledWith({ errors: "Logo must be smaller than 2MB" });
  });

  it("keeps the current draft and shows a generic error when PUT throws", async () => {
    h.saveTemplate.mockRejectedValue(new Error("network"));
    const user = userEvent.setup();
    await renderForm();
    await user.type(screen.getByLabelText(/Brand name/), " updated");
    await act(async () => latestActions().onSave());
    expect(h.showErrorToast).toHaveBeenCalledWith({ errors: "Failed to save template" });
    expect(h.showSuccessToast).not.toHaveBeenCalled();
    expect(latestActions().isDirty).toBe(true);
  });

  it("skips completion and saves when the logo upload does not require it", async () => {
    h.getPresignedUrl.mockResolvedValue({
      isSuccess: true,
      uploadUrl: "u",
      fileId: "f1",
      uploadCompletionRequired: false,
    });
    h.uploadFile.mockResolvedValue({});
    h.getFileByFileId.mockResolvedValue({ url: "https://cdn.example.com/light.png" });
    const user = userEvent.setup();
    await renderForm();

    await user.upload(
      document.getElementById("client-logo-upload-light") as HTMLInputElement,
      new File(["x"], "light.png", { type: "image/png" }),
    );
    await act(async () => latestActions().onSave());

    expect(h.completeUpload).not.toHaveBeenCalled();
    expect(h.saveTemplate.mock.calls[0][0].branding.logoUrlLight).toBe(
      "https://cdn.example.com/light.png",
    );
  });

  it("calls completion and saves the resolved URL when the logo is verified", async () => {
    h.getPresignedUrl.mockResolvedValue({
      isSuccess: true,
      uploadUrl: "u",
      fileId: "f1",
      fileVersionId: "v1",
      uploadCompletionRequired: true,
    });
    h.uploadFile.mockResolvedValue({});
    h.completeUpload.mockResolvedValue({ isSuccess: true, verificationStatus: "Verified" });
    h.getFileByFileId.mockResolvedValue({ url: "https://cdn.example.com/light.png" });
    const user = userEvent.setup();
    await renderForm();

    await user.upload(
      document.getElementById("client-logo-upload-light") as HTMLInputElement,
      new File(["x"], "light.png", { type: "image/png" }),
    );
    await act(async () => latestActions().onSave());

    expect(h.completeUpload).toHaveBeenCalledWith({ fileId: "f1", fileVersionId: "v1" });
    expect(h.saveTemplate.mock.calls[0][0].branding.logoUrlLight).toBe(
      "https://cdn.example.com/light.png",
    );
  });

  it("shows a generic error and does not save when the logo is rejected", async () => {
    h.getPresignedUrl.mockResolvedValue({
      isSuccess: true,
      uploadUrl: "u",
      fileId: "f1",
      fileVersionId: "v1",
      uploadCompletionRequired: true,
    });
    h.uploadFile.mockResolvedValue({});
    h.completeUpload.mockResolvedValue({
      isSuccess: true,
      verificationStatus: "Rejected",
      rejectionReason: "real_file_type_mismatch",
    });
    const user = userEvent.setup();
    await renderForm();

    await user.upload(
      document.getElementById("client-logo-upload-light") as HTMLInputElement,
      new File(["x"], "light.png", { type: "image/png" }),
    );
    await act(async () => latestActions().onSave());

    expect(h.showErrorToast).toHaveBeenCalledWith({ errors: "Failed to save template" });
    expect(h.saveTemplate).not.toHaveBeenCalled();
  });

  describe("Show animation panel switch", () => {
    const animationSwitch = () => screen.getByRole("switch", { name: "Show animation panel" });
    const withPanel = (showAnimationPanel: boolean) => {
      const template = structuredClone(DEFAULT_OIDC_UI_TEMPLATE);
      template.layout.showAnimationPanel = showAnimationPanel;
      return template;
    };
    const renderLayoutTab = () => renderForm("?section=layout");

    it("H1/H7: renders checked on a fourth Layout tab", async () => {
      const user = userEvent.setup();
      await renderForm();
      const sections = screen.getByRole("tablist", { name: "Template sections" });
      expect(
        within(sections)
          .getAllByRole("tab")
          .map((tab) => tab.textContent),
      ).toEqual(["Branding", "Theme", "Pages", "Layout"]);
      expect(screen.queryByRole("switch", { name: "Show animation panel" })).toBeNull();

      await user.click(screen.getByRole("tab", { name: "Layout" }));
      expect(screen.getByRole("heading", { name: "Layout" })).toBeTruthy();
      expect(screen.getByText("Choose what appears on your sign-in pages.")).toBeTruthy();
      expect(animationSwitch().getAttribute("aria-checked")).toBe("true");
      expect(latestActions().isDirty).toBe(false);
    });

    it("H2: renders unchecked and not dirty when the stored value is false", async () => {
      h.useGetOidcTemplate.mockReturnValue({
        data: withPanel(false),
        isLoading: false,
        isError: false,
      });
      await renderLayoutTab();
      expect(animationSwitch().getAttribute("aria-checked")).toBe("false");
      expect(latestActions().isDirty).toBe(false);
    });

    it.each([
      ["a null template", null],
      ["a template with no layout", "missing"],
      ["layout: null", "null"],
      ["showAnimationPanel: null", "null-value"],
    ])("C1: renders checked and not dirty for %s", async (_label, variant) => {
      let data: unknown = null;
      if (variant !== null) {
        const template = structuredClone(DEFAULT_OIDC_UI_TEMPLATE) as unknown as Record<
          string,
          unknown
        >;
        if (variant === "missing") delete template.layout;
        if (variant === "null") template.layout = null;
        if (variant === "null-value") template.layout = { showAnimationPanel: null };
        data = template;
      }
      h.useGetOidcTemplate.mockReturnValue({ data, isLoading: false, isError: false });
      await renderLayoutTab();
      expect(animationSwitch().getAttribute("aria-checked")).toBe("true");
      expect(latestActions().isDirty).toBe(false);
    });

    it("C7: is not rendered while the template is loading", () => {
      h.useGetOidcTemplate.mockReturnValue({ data: undefined, isLoading: true, isError: false });
      renderOidcForm();
      expect(screen.queryByRole("switch", { name: "Show animation panel" })).toBeNull();
    });

    it("H8: exposes the helper text as its description and toggles on Space", async () => {
      const user = userEvent.setup();
      await renderLayoutTab();
      const panelSwitch = animationSwitch();
      const describedBy = panelSwitch.getAttribute("aria-describedby");
      expect(describedBy && document.getElementById(describedBy)?.textContent).toBe(
        "When off, sign-in, sign-up, activation and reset-password pages show only the form, in a centered card. The live preview always shows the form only.",
      );

      panelSwitch.focus();
      await user.keyboard(" ");
      expect(animationSwitch().getAttribute("aria-checked")).toBe("false");
    });

    it("H3/H9: toggling marks the form dirty, leaves the preview alone, and makes no request", async () => {
      const user = userEvent.setup();
      await renderLayoutTab();
      const previewBefore = JSON.parse(screen.getByTestId("preview-template").textContent ?? "");

      await user.click(animationSwitch());

      expect(animationSwitch().getAttribute("aria-checked")).toBe("false");
      expect(latestActions().isDirty).toBe(true);
      expect(latestActions().isValid).toBe(true);
      const previewAfter = JSON.parse(screen.getByTestId("preview-template").textContent ?? "");
      // Only the layout flag differs; the preview's rendered content is unchanged.
      expect({ ...previewAfter, layout: undefined }).toEqual({
        ...previewBefore,
        layout: undefined,
      });
      expect(h.saveTemplate).not.toHaveBeenCalled();
      expect(h.getPresignedUrl).not.toHaveBeenCalled();
    });

    it("H4/H11: saves the switch state in a single PUT and returns to a clean baseline", async () => {
      const user = userEvent.setup();
      await renderLayoutTab();
      await user.click(animationSwitch());

      await act(async () => latestActions().onSave());

      expect(h.saveTemplate).toHaveBeenCalledTimes(1);
      expect(h.saveTemplate.mock.calls[0][0].layout).toEqual({ showAnimationPanel: false });
      expect(h.showSuccessToast).toHaveBeenCalledWith({
        description: "Template saved successfully",
      });
      await waitFor(() => expect(latestActions().isDirty).toBe(false));
      expect(animationSwitch().getAttribute("aria-checked")).toBe("false");
    });

    it("H5: Undo restores the saved value and clears the dirty state", async () => {
      const user = userEvent.setup();
      await renderLayoutTab();
      await user.click(animationSwitch());
      expect(latestActions().isDirty).toBe(true);

      act(() => latestActions().onUndo());

      expect(animationSwitch().getAttribute("aria-checked")).toBe("true");
      expect(latestActions().isDirty).toBe(false);
    });

    it("H6: Save page sends the saved layout and keeps the unsaved switch change in the draft", async () => {
      const user = userEvent.setup();
      await renderLayoutTab();
      await user.click(animationSwitch());

      await user.click(screen.getByRole("tab", { name: "Pages" }));
      await user.click(screen.getByRole("tab", { name: "Login" }));
      await user.type(screen.getByLabelText(/Heading/), " updated");
      await user.click(screen.getByRole("button", { name: "Save Login page" }));

      await waitFor(() => expect(h.saveTemplate).toHaveBeenCalledTimes(1));
      expect(h.saveTemplate.mock.calls[0][0].layout).toEqual({ showAnimationPanel: true });
      await waitFor(() => expect(h.showSuccessToast).toHaveBeenCalled());
      expect(latestActions().isDirty).toBe(true);

      await user.click(screen.getByRole("tab", { name: "Layout" }));
      expect(animationSwitch().getAttribute("aria-checked")).toBe("false");
    });

    it("H10: keeps an unsaved switch change across tab switches", async () => {
      const user = userEvent.setup();
      await renderLayoutTab();
      await user.click(animationSwitch());

      await user.click(screen.getByRole("tab", { name: "Theme" }));
      await user.click(screen.getByRole("tab", { name: "Layout" }));

      expect(animationSwitch().getAttribute("aria-checked")).toBe("false");
    });

    it("C9: an unrelated save never resets a stored false", async () => {
      h.useGetOidcTemplate.mockReturnValue({
        data: withPanel(false),
        isLoading: false,
        isError: false,
      });
      const user = userEvent.setup();
      await renderForm();
      await user.type(screen.getByLabelText(/Brand name/), " updated");

      await act(async () => latestActions().onSave());

      expect(h.saveTemplate.mock.calls[0][0].layout).toEqual({ showAnimationPanel: false });
    });

    it("C4: is disabled while a save is in progress", async () => {
      let resolveSave: (value: unknown) => void = () => {};
      h.saveTemplate.mockReturnValue(new Promise((resolve) => (resolveSave = resolve)));
      const user = userEvent.setup();
      await renderLayoutTab();
      await user.click(animationSwitch());

      let saving: Promise<void> = Promise.resolve();
      act(() => {
        saving = latestActions().onSave();
      });
      await waitFor(() => expect(animationSwitch()).toHaveProperty("disabled", true));

      await act(async () => {
        resolveSave({ isSuccess: true });
        await saving;
      });
      expect(animationSwitch()).toHaveProperty("disabled", false);
    });

    it("C5/E7: a failed save keeps the switch off, maps the error, and stays dirty", async () => {
      h.saveTemplate.mockResolvedValue({
        isSuccess: false,
        errors: { "Branding.BrandName": "server brand error" },
      });
      const user = userEvent.setup();
      await renderLayoutTab();
      await user.click(animationSwitch());

      await act(async () => latestActions().onSave());

      expect(h.showErrorToast).toHaveBeenCalledWith({
        errors: { "Branding.BrandName": "Brand name: server brand error" },
      });
      expect(animationSwitch().getAttribute("aria-checked")).toBe("false");
      expect(latestActions().isDirty).toBe(true);
      await user.click(screen.getByRole("tab", { name: "Branding" }));
      expect(screen.getByText("Brand name server brand error")).toBeTruthy();
    });

    it("C5: a network error keeps the switch off and stays dirty", async () => {
      h.saveTemplate.mockRejectedValue(new Error("network"));
      const user = userEvent.setup();
      await renderLayoutTab();
      await user.click(animationSwitch());

      await act(async () => latestActions().onSave());

      expect(h.showErrorToast).toHaveBeenCalledWith({ errors: "Failed to save template" });
      expect(animationSwitch().getAttribute("aria-checked")).toBe("false");
      expect(latestActions().isDirty).toBe(true);
    });

    it("C6: toggling does not bypass validation elsewhere in the draft", async () => {
      const user = userEvent.setup();
      await renderForm();
      await user.clear(screen.getByLabelText(/Brand name/));
      await user.click(screen.getByRole("tab", { name: "Layout" }));
      await user.click(animationSwitch());

      expect(latestActions().isValid).toBe(false);
      await act(async () => latestActions().onSave());
      expect(h.saveTemplate).not.toHaveBeenCalled();
    });

    it("C8: uploads a pending logo first, then sends the URL and the switch in one PUT", async () => {
      h.getPresignedUrl.mockResolvedValue({ isSuccess: true, uploadUrl: "u", fileId: "f1" });
      h.uploadFile.mockResolvedValue({});
      h.getFileByFileId.mockResolvedValue({ url: "https://cdn.example.com/light.png" });
      const user = userEvent.setup();
      await renderForm();
      await user.upload(
        document.getElementById("client-logo-upload-light") as HTMLInputElement,
        new File(["x"], "light.png", { type: "image/png" }),
      );
      await user.click(screen.getByRole("tab", { name: "Layout" }));
      await user.click(animationSwitch());

      await act(async () => latestActions().onSave());

      expect(h.uploadFile).toHaveBeenCalledTimes(1);
      expect(h.saveTemplate).toHaveBeenCalledTimes(1);
      expect(h.uploadFile.mock.invocationCallOrder[0]).toBeLessThan(
        h.saveTemplate.mock.invocationCallOrder[0],
      );
      const payload = h.saveTemplate.mock.calls[0][0];
      expect(payload.branding.logoUrlLight).toBe("https://cdn.example.com/light.png");
      expect(payload.layout).toEqual({ showAnimationPanel: false });
    });
  });
});

// #414 §6.3 (story #409 rule 12): the IAM login page's email step as an "Email first" page.
describe("Email first page (#414)", () => {
  const EMAIL_FIRST_DEFAULTS = {
    heading: "Sign in",
    emailLabel: "Email",
    continueButton: "Continue",
    providerChoiceHeading: "Choose how to sign in",
    redirectingMessage: "Taking you to {provider}\u2026",
    signInAnotherWayLink: "Sign in another way",
    useDifferentEmailLink: "Use a different email",
    noMatchMessage: "We couldn't find a company sign-in for this email. Choose how to sign in.",
  };
  const FIELD_LABELS = [
    "Heading",
    "Email label",
    "Continue button",
    "Provider choice heading",
    "Redirecting message",
    "Sign in another way link",
    "Use a different email link",
    "No match message",
  ];
  const withoutEmailFirst = () => {
    const template = structuredClone(DEFAULT_OIDC_UI_TEMPLATE) as unknown as {
      pages: Record<string, unknown>;
    };
    delete template.pages.emailFirst;
    return template;
  };
  const openEmailFirst = async (user: ReturnType<typeof userEvent.setup>) => {
    await renderForm();
    await user.click(screen.getByRole("tab", { name: "Pages" }));
    await user.click(screen.getByRole("tab", { name: "Email first" }));
  };
  // A label is the field name, then its required mark.
  const field = (label: string) =>
    screen.getByLabelText((content) => content.startsWith(label)) as
      HTMLInputElement | HTMLTextAreaElement;

  it("H10: lists 8 page tabs with Email first right after Login", async () => {
    const user = userEvent.setup();
    await renderForm();
    await user.click(screen.getByRole("tab", { name: "Pages" }));
    const pages = within(screen.getByRole("tablist", { name: "OIDC page" }))
      .getAllByRole("tab")
      .map((tab) => tab.textContent);
    expect(pages).toEqual([
      "Signup",
      "Login",
      "Email first",
      "Forgot Password",
      "Reset Password",
      "Activation",
      "MFA",
      "Account Selector",
    ]);
  });

  it("H11, H14: a template without emailFirst shows its 8 fields filled with the defaults", async () => {
    h.useGetOidcTemplate.mockReturnValue({
      data: withoutEmailFirst(),
      isLoading: false,
      isError: false,
    });
    const user = userEvent.setup();
    await openEmailFirst(user);
    expect(screen.getByText("8 editable fields")).toBeTruthy();
    expect(screen.getByTestId("preview").getAttribute("data-page")).toBe("emailFirst");
    expect(FIELD_LABELS.map((label) => field(label).value)).toEqual(
      Object.values(EMAIL_FIRST_DEFAULTS),
    );
    expect(screen.getByLabelText(/Footer/)).toBeTruthy();
    expect(screen.getByText("{provider} is replaced with the provider's name.")).toBeTruthy();
    expect(latestActions().isDirty).toBe(false);
    expect(latestActions().isValid).toBe(true);
  });

  it("H14: null page or null fields load as the defaults", async () => {
    const template = withoutEmailFirst();
    template.pages.emailFirst = { ...EMAIL_FIRST_DEFAULTS, heading: null, continueButton: "Go" };
    h.useGetOidcTemplate.mockReturnValue({ data: template, isLoading: false, isError: false });
    const user = userEvent.setup();
    await openEmailFirst(user);
    expect(field("Heading").value).toBe("Sign in");
    expect(field("Continue button").value).toBe("Go");
  });

  it("H11: shows the stored texts", async () => {
    const template = withoutEmailFirst();
    template.pages.emailFirst = { ...EMAIL_FIRST_DEFAULTS, heading: "Welcome back" };
    h.useGetOidcTemplate.mockReturnValue({ data: template, isLoading: false, isError: false });
    const user = userEvent.setup();
    await openEmailFirst(user);
    expect(field("Heading").value).toBe("Welcome back");
  });

  it("C11: the two messages take 500 characters, every other field keeps 200", async () => {
    const user = userEvent.setup();
    await openEmailFirst(user);
    expect(field("Redirecting message").tagName).toBe("TEXTAREA");
    expect(field("No match message").tagName).toBe("TEXTAREA");
    expect(field("Redirecting message").maxLength).toBe(500);
    expect(field("No match message").maxLength).toBe(500);
    for (const label of FIELD_LABELS.filter((l) => !l.endsWith("message"))) {
      expect(field(label).maxLength).toBe(200);
    }
    await user.click(screen.getByRole("tab", { name: "Login" }));
    expect(field("Activation error message").maxLength).toBe(200);
  });

  it("C11: an empty or whitespace-only field shows its error and blocks both saves", async () => {
    const user = userEvent.setup();
    await openEmailFirst(user);
    await user.clear(field("Heading"));
    expect(screen.getByText("Heading must be between 1 and 200 characters")).toBeTruthy();
    expect(latestActions().isValid).toBe(false);
    expect(
      (screen.getByRole("button", { name: "Save Email first page" }) as HTMLButtonElement).disabled,
    ).toBe(true);

    await user.type(field("Heading"), "E2E Sign in");
    fireEvent.change(field("No match message"), { target: { value: "   " } });
    expect(screen.getByText("No match message must be between 1 and 500 characters")).toBeTruthy();
    expect(latestActions().isValid).toBe(false);
  });

  it("Ex 7 / H13: Save page sends 9 page keys with the draft Email first and shows its toast", async () => {
    h.useGetOidcTemplate.mockReturnValue({
      data: withoutEmailFirst(),
      isLoading: false,
      isError: false,
    });
    const user = userEvent.setup();
    await openEmailFirst(user);
    await user.clear(field("Heading"));
    await user.type(field("Heading"), "Welcome");
    await user.click(screen.getByRole("button", { name: "Save Email first page" }));

    await waitFor(() => expect(h.saveTemplate).toHaveBeenCalledTimes(1));
    const payload = h.saveTemplate.mock.calls[0][0];
    expect(Object.keys(payload.pages)).toHaveLength(9);
    expect(payload.pages.emailFirst).toEqual({ ...EMAIL_FIRST_DEFAULTS, heading: "Welcome" });
    expect(h.showSuccessToast).toHaveBeenCalledWith({
      description: "Email first page saved successfully",
    });
  });

  it("H13: Save page on Email first leaves another page's pending edit out", async () => {
    const user = userEvent.setup();
    await renderForm();
    await user.click(screen.getByRole("tab", { name: "Pages" }));
    await user.click(screen.getByRole("tab", { name: "Login" }));
    await user.clear(field("Heading"));
    await user.type(field("Heading"), "Unsaved login heading");
    await user.click(screen.getByRole("tab", { name: "Email first" }));
    await user.clear(field("Continue button"));
    await user.type(field("Continue button"), "Next");
    await user.click(screen.getByRole("button", { name: "Save Email first page" }));

    await waitFor(() => expect(h.saveTemplate).toHaveBeenCalledTimes(1));
    const payload = h.saveTemplate.mock.calls[0][0];
    expect(payload.pages.emailFirst.continueButton).toBe("Next");
    expect(payload.pages.login.heading).toBe(DEFAULT_OIDC_UI_TEMPLATE.pages.login.heading);
  });

  it("H13, C18: a null template's first whole save sends 9 page keys with all 8 Email first texts", async () => {
    h.useGetOidcTemplate.mockReturnValue({ data: null, isLoading: false, isError: false });
    const user = userEvent.setup();
    await openEmailFirst(user);
    await user.clear(field("Use a different email link"));
    await user.type(field("Use a different email link"), "Not you?");
    await act(async () => latestActions().onSave());

    await waitFor(() => expect(h.saveTemplate).toHaveBeenCalledTimes(1));
    const payload = h.saveTemplate.mock.calls[0][0];
    expect(Object.keys(payload.pages)).toHaveLength(9);
    expect(payload.pages.emailFirst).toEqual({
      ...EMAIL_FIRST_DEFAULTS,
      useDifferentEmailLink: "Not you?",
    });
  });

  it("C12: an IAM error on Pages.EmailFirst.* shows inline and names page and field in the toast", async () => {
    h.saveTemplate.mockResolvedValue({
      isSuccess: false,
      errors: { "Pages.EmailFirst.RedirectingMessage": "must be between 1 and 500 characters" },
    });
    const user = userEvent.setup();
    await openEmailFirst(user);
    await user.type(field("Redirecting message"), " now");
    await user.click(screen.getByRole("button", { name: "Save Email first page" }));

    expect(
      await screen.findByText("Redirecting message must be between 1 and 500 characters"),
    ).toBeTruthy();
    expect(h.showErrorToast).toHaveBeenCalledTimes(1);
    expect(JSON.stringify(h.showErrorToast.mock.calls[0][0])).toContain(
      "Email first · Redirecting message",
    );
  });
});

describe("OidcBrandingForm access (SPEC37 Appendix B)", () => {
  const renderAs = async (grants: string[]) => {
    render(
      <WithGrants grants={grants}>
        <NuqsTestingAdapter hasMemory searchParams="">
          <OidcBrandingForm />
        </NuqsTestingAdapter>
      </WithGrants>,
    );
    await screen.findByRole("tab", { name: "Branding" });
  };

  it("view only: no logo upload", async () => {
    await renderAs(["oidc::view"]);
    expect(screen.queryAllByRole("button", { name: /Browse files/ })).toHaveLength(0);
  });

  it("oidc::manage brings the logo upload", async () => {
    await renderAs(["oidc::view", "oidc::manage"]);
    expect((await screen.findAllByRole("button", { name: /Browse files/ })).length).toBeGreaterThan(
      0,
    );
  });
});
