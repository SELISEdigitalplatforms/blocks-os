import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { DialogTrigger } from "@/components/ui-kits/dialog/dialog";
import type { ICaptchaV3Config } from "../../models/captcha-v3";

const h = vi.hoisted(() => ({
  mutateAsync: vi.fn(),
  isPending: false,
  showErrorToast: vi.fn(),
  showSuccessToast: vi.fn(),
}));

vi.mock("../../hooks/use-captcha-v3", () => ({
  useSaveCaptchaV3Config: () => ({ mutateAsync: h.mutateAsync, isPending: h.isPending }),
}));
vi.mock("@/hooks/use-toast", () => ({
  showErrorToast: h.showErrorToast,
  showSuccessToast: h.showSuccessToast,
}));

import { ConfigureRecaptchaV3Modal } from "./configure-recaptcha-v3-modal";

const HELP = "0.0 accepts almost everyone, 1.0 is the strictest. Start with 0.5.";
const THRESHOLD_ERROR = "Enter a number from 0.0 to 1.0.";

const saved = (over: Partial<ICaptchaV3Config> = {}): ICaptchaV3Config => ({
  isEnable: true,
  captchaKey: "site-key-v3",
  threshold: 0.5,
  secretId: "sec-v3",
  secretStatus: "active",
  isUsable: true,
  captchaRuleCount: 0,
  ...over,
});

const renderModal = (settings?: ICaptchaV3Config | null) =>
  render(
    <ConfigureRecaptchaV3Modal settings={settings}>
      <DialogTrigger asChild>
        <button type="button">Open</button>
      </DialogTrigger>
    </ConfigureRecaptchaV3Modal>,
  );

const open = async (user: ReturnType<typeof userEvent.setup>) => {
  await user.click(screen.getByRole("button", { name: "Open" }));
};

const threshold = () => screen.getByRole("spinbutton");

describe("ConfigureRecaptchaV3Modal", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.isPending = false;
    h.mutateAsync.mockResolvedValue(saved({ isEnable: false }));
  });

  it("sets up v3 switched off with 0.5 as threshold and the typed secret", async () => {
    const user = userEvent.setup();
    renderModal(null);
    await open(user);

    expect(await screen.findByRole("heading", { name: "Set up reCAPTCHA v3" })).toBeTruthy();
    expect((threshold() as HTMLInputElement).value).toBe("0.5");
    expect(screen.getByText(HELP)).toBeTruthy();
    const save = screen.getByRole("button", { name: "Save" });
    expect((save as HTMLButtonElement).disabled).toBe(true);

    await user.type(screen.getByPlaceholderText("Enter site key"), " site-1 ");
    await user.type(screen.getByPlaceholderText("Enter secret key"), "secret-1");
    await waitFor(() => expect((save as HTMLButtonElement).disabled).toBe(false));
    await user.click(save);

    await waitFor(() =>
      expect(h.mutateAsync).toHaveBeenCalledWith({
        isEnable: false,
        captchaKey: "site-1",
        threshold: 0.5,
        captchaSecret: "secret-1",
      }),
    );
    expect(h.showSuccessToast).toHaveBeenCalledWith({ description: "reCAPTCHA v3 settings saved" });
    await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
  });

  it("links the help text and, when invalid, the error to the threshold field", async () => {
    const user = userEvent.setup();
    renderModal(null);
    await open(user);

    const field = threshold();
    const help = screen.getByText(HELP);
    expect(field.getAttribute("aria-describedby")).toContain(help.id);

    await user.clear(field);
    await user.type(field, "1.1");

    const error = await screen.findByText(THRESHOLD_ERROR);
    expect(field.getAttribute("aria-describedby")).toContain(error.id);
    expect(field.getAttribute("aria-invalid")).toBe("true");
    expect((screen.getByRole("button", { name: "Save" }) as HTMLButtonElement).disabled).toBe(true);
  });

  it.each(["-0.1", "", "abc"])("refuses %j as threshold at the field", async (value) => {
    const user = userEvent.setup();
    renderModal(saved());
    await open(user);

    await user.clear(threshold());
    if (value) await user.type(threshold(), value);

    expect(await screen.findByText(THRESHOLD_ERROR)).toBeTruthy();
  });

  it("an edit keeps the switch and the stored secret when the secret field is left empty", async () => {
    const user = userEvent.setup();
    renderModal(saved({ isEnable: true }));
    await open(user);

    expect(await screen.findByRole("heading", { name: "Edit reCAPTCHA v3" })).toBeTruthy();
    const secret = screen.getByPlaceholderText(
      "Leave blank to keep the current secret",
    ) as HTMLInputElement;
    expect(secret.value).toBe("");
    expect((screen.getByPlaceholderText("Enter site key") as HTMLInputElement).value).toBe(
      "site-key-v3",
    );
    const update = screen.getByRole("button", { name: "Update Changes" });
    expect((update as HTMLButtonElement).disabled).toBe(true);

    await user.clear(threshold());
    await user.type(threshold(), "0.7");
    await user.click(update);

    await waitFor(() =>
      expect(h.mutateAsync).toHaveBeenCalledWith({
        isEnable: true,
        captchaKey: "site-key-v3",
        threshold: 0.7,
      }),
    );
  });

  it("an archived secret needs a new one, with the notice of today's cards", async () => {
    const user = userEvent.setup();
    renderModal(saved({ secretStatus: "archived", isUsable: false }));
    await open(user);

    expect(
      await screen.findByText(
        "The linked secret was archived. Enter a new value to repair this configuration.",
      ),
    ).toBeTruthy();
    await user.click(screen.getByRole("button", { name: "Update Changes" }));

    expect(
      await screen.findByText("A new secret is required to repair this configuration."),
    ).toBeTruthy();
    expect(h.mutateAsync).not.toHaveBeenCalled();
  });

  it.each([
    [
      { errors: { code: "captcha_required_by_api_rules", count: "3" } },
      "3 APIs need a captcha. Switch it off for them on the API Verification page, or enable a working reCAPTCHA v2 or hCaptcha configuration first.",
    ],
    [
      { errors: { code: "captcha_required_by_api_rules", count: "1" } },
      "1 API needs a captcha. Switch it off for it on the API Verification page, or enable a working reCAPTCHA v2 or hCaptcha configuration first.",
    ],
    [{ errors: { code: "captcha_v3_threshold_invalid" } }, THRESHOLD_ERROR],
    [{ errors: { code: "captcha_v3_site_key_required" } }, "Site key is required"],
    [
      { errors: { code: "captcha_v3_secret_required" } },
      "reCAPTCHA v3 needs an active secret. Enter a new secret key, or unlock the current one under Secrets.",
    ],
  ])(
    "a refused save keeps the dialog open with its input and says why (%j)",
    async (error, text) => {
      h.mutateAsync.mockRejectedValue(error);
      const user = userEvent.setup();
      renderModal(saved());
      await open(user);

      await user.clear(threshold());
      await user.type(threshold(), "0.9");
      await user.click(screen.getByRole("button", { name: "Update Changes" }));

      await waitFor(() => expect(h.showErrorToast).toHaveBeenCalledWith({ errors: text }));
      expect(screen.getByRole("dialog")).toBeTruthy();
      expect((threshold() as HTMLInputElement).value).toBe("0.9");
    },
  );

  it("any other failure shows the server's errors", async () => {
    h.mutateAsync.mockRejectedValue({ errors: { message: "boom" } });
    const user = userEvent.setup();
    renderModal(saved());
    await open(user);

    await user.clear(threshold());
    await user.type(threshold(), "0.9");
    await user.click(screen.getByRole("button", { name: "Update Changes" }));

    await waitFor(() =>
      expect(h.showErrorToast).toHaveBeenCalledWith({ errors: { message: "boom" } }),
    );
  });

  it("keeps the confirm button disabled while saving", async () => {
    h.isPending = true;
    const user = userEvent.setup();
    renderModal(saved());
    await open(user);

    expect((screen.getByRole("button", { name: "Saving..." }) as HTMLButtonElement).disabled).toBe(
      true,
    );
  });
});
